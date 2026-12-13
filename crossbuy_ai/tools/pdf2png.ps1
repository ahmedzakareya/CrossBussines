# PDF -> ONE PNG, with Windows' own PDF renderer (Windows.Data.Pdf, WinRT) - no package to install.
#
# A supplier's invoice often arrives as a PDF, not a photo. The reader reads pictures, so the PDF's first pages
# (at most -MaxPages) are rendered at a width fit for OCR and stacked top to bottom into one picture, which then
# goes through exactly the same reading as a photographed invoice.
#
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File pdf2png.ps1 -Path in.pdf -Out out.png
# Prints {"pages": n, "rendered": k, "width": w, "height": h} or {"error": "..."}.
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [Parameter(Mandatory = $true)][string]$Out,
    [int]$MaxPages = 3,
    [int]$Width = 2000
)
$ErrorActionPreference = 'Stop'
try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    Add-Type -AssemblyName System.Drawing
    $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
    $null = [Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType = WindowsRuntime]
    $null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]

    $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
    $asAction = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' } | Select-Object -First 1
    function Wait-Op($op, [type]$t) { $task = $asTask.MakeGenericMethod($t).Invoke($null, @($op)); $task.Wait() | Out-Null; $task.Result }
    function Wait-Act($op) { $task = $asAction.Invoke($null, @($op)); $task.Wait() | Out-Null }

    $file = Wait-Op ([Windows.Storage.StorageFile]::GetFileFromPathAsync((Resolve-Path $Path).Path)) ([Windows.Storage.StorageFile])
    $doc = Wait-Op ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
    $count = [int]$doc.PageCount
    $take = [Math]::Min($count, $MaxPages)
    $bitmaps = @()
    for ($i = 0; $i -lt $take; $i++) {
        $page = $doc.GetPage([uint32]$i)
        $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
        $opt.DestinationWidth = [uint32]$Width
        $opt.DestinationHeight = [uint32][Math]::Round($page.Size.Height * $Width / [Math]::Max(1.0, $page.Size.Width))
        $opt.BackgroundColor = [Windows.UI.Color]::FromArgb(255, 255, 255, 255)
        $stream = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
        Wait-Act ($page.RenderToStreamAsync($stream, $opt))
        $net = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream.GetInputStreamAt(0))
        $ms = New-Object System.IO.MemoryStream; $net.CopyTo($ms); $ms.Position = 0
        $bitmaps += [System.Drawing.Bitmap]::FromStream($ms)
        $page.Dispose()
    }
    if ($bitmaps.Count -eq 0) { '{"error":"no_pages"}'; exit 0 }
    $w = ($bitmaps | Measure-Object -Property Width -Maximum).Maximum
    $h = ($bitmaps | Measure-Object -Property Height -Sum).Sum
    $sheet = New-Object System.Drawing.Bitmap ([int]$w), ([int]$h)
    $g = [System.Drawing.Graphics]::FromImage($sheet); $g.Clear([System.Drawing.Color]::White)
    $y = 0; foreach ($b in $bitmaps) { $g.DrawImage($b, 0, $y, $b.Width, $b.Height); $y += $b.Height; $b.Dispose() }
    $sheet.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $sheet.Dispose()
    (@{ pages = $count; rendered = $take; width = [int]$w; height = [int]$h } | ConvertTo-Json -Compress)
} catch {
    (@{ error = $_.Exception.Message } | ConvertTo-Json -Compress)
}
