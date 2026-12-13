# CrossBuy — the words in a picture, read by WINDOWS ITSELF (Windows.Media.Ocr), on this machine.
#
# No external AI and nothing installed: the OCR engine and its Arabic and English recognisers ship with Windows,
# and Windows PowerShell reaches them directly. Called by the AI service (app/ml/ocr.py) with an image file it wrote
# to its own temporary folder; prints ONE JSON object and nothing else:
#   {"language":"ar-SA","lines":[{"text":"...","x":0,"y":0,"w":0,"h":0}, ...], "angle": 0.0}
# Each line carries its box, so the reader can rebuild a table's rows from positions rather than guess.
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Language = 'ar-SA',
    # ENLARGE BEFORE READING. Windows' recogniser misses text a dozen pixels tall — a screenshot's table row, a phone
    # photo taken from a step back. Boxes are reported back at the ORIGINAL size, so the caller's rows are unchanged.
    # 0 = AUTOMATIC: bring the long side to about 4400 px, at most 3x, never smaller. A 1437 px screenshot lost a table
    # row at 2x and read it whole at 3x; a phone photo (4000 px) is left as it is.
    [double]$Scale = 0
)
$ErrorActionPreference = 'Stop'
try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
    function Wait-Op($op, [type]$type) { $t = $asTask.MakeGenericMethod($type).Invoke($null, @($op)); $t.Wait(-1) | Out-Null; $t.Result }

    [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime] | Out-Null
    [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime] | Out-Null
    [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType = WindowsRuntime] | Out-Null
    [Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime] | Out-Null

    $file = Wait-Op ([Windows.Storage.StorageFile]::GetFileFromPathAsync((Resolve-Path $Path).Path)) ([Windows.Storage.StorageFile])
    $stream = Wait-Op ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
    $decoder = Wait-Op ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
    if ($Scale -le 0) { $Scale = [Math]::Min(3.0, [Math]::Max(1.0, 4400.0 / [Math]::Max($decoder.PixelWidth, $decoder.PixelHeight))) }
    if ([Math]::Max($decoder.PixelWidth, $decoder.PixelHeight) * $Scale -gt [Windows.Media.Ocr.OcrEngine]::MaxImageDimension) {
        $Scale = [Math]::Max(1.0, [Windows.Media.Ocr.OcrEngine]::MaxImageDimension / [Math]::Max($decoder.PixelWidth, $decoder.PixelHeight))
    }
    if ($Scale -gt 1.0) {
        $t = New-Object Windows.Graphics.Imaging.BitmapTransform
        $t.ScaledWidth = [uint32][Math]::Round($decoder.PixelWidth * $Scale)
        $t.ScaledHeight = [uint32][Math]::Round($decoder.PixelHeight * $Scale)
        $t.InterpolationMode = [Windows.Graphics.Imaging.BitmapInterpolationMode]::Fant
        $bitmap = Wait-Op ($decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8,
            [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied, $t,
            [Windows.Graphics.Imaging.ExifOrientationMode]::RespectExifOrientation,
            [Windows.Graphics.Imaging.ColorManagementMode]::DoNotColorManage)) ([Windows.Graphics.Imaging.SoftwareBitmap])
    } else {
        $Scale = 1.0
        $bitmap = Wait-Op ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
    }

    $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new($Language))
    if ($null -eq $engine) { @{ error = "no_recognizer:$Language" } | ConvertTo-Json -Compress; exit 2 }
    if ($bitmap.PixelWidth -gt [Windows.Media.Ocr.OcrEngine]::MaxImageDimension -or $bitmap.PixelHeight -gt [Windows.Media.Ocr.OcrEngine]::MaxImageDimension) {
        @{ error = 'too_large' } | ConvertTo-Json -Compress; exit 3
    }
    $result = Wait-Op ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])

    $lines = foreach ($line in $result.Lines) {
        $xs = $line.Words | ForEach-Object { $_.BoundingRect }
        $x = ($xs | Measure-Object X -Minimum).Minimum; $y = ($xs | Measure-Object Y -Minimum).Minimum
        $r = ($xs | ForEach-Object { $_.X + $_.Width } | Measure-Object -Maximum).Maximum
        $b = ($xs | ForEach-Object { $_.Y + $_.Height } | Measure-Object -Maximum).Maximum
        [ordered]@{ text = $line.Text; x = [int]($x / $Scale); y = [int]($y / $Scale); w = [int](($r - $x) / $Scale); h = [int](($b - $y) / $Scale) }
    }
    $out = [ordered]@{ language = $Language; angle = $result.TextAngle; width = $decoder.PixelWidth; height = $decoder.PixelHeight; scale = $Scale; lines = @($lines) }
    # UTF-8 out, whatever the console code page is: Arabic must not become question marks on the way to Python.
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    [Console]::Out.Write(($out | ConvertTo-Json -Depth 5 -Compress))
} catch {
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    [Console]::Out.Write((@{ error = ('failed:' + $_.Exception.GetType().Name); detail = $_.Exception.Message; at = $_.InvocationInfo.PositionMessage } | ConvertTo-Json -Compress))
    exit 1
}
