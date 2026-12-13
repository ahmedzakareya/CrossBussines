# CrossBuy - straighten a tilted photo before it is read again (System.Drawing, part of Windows; nothing installed).
# A phone photo taken at a slant leaves each printed row climbing across the page, so its cells fall into different
# rows. Windows' OCR reports the slant (TextAngle); this turns the picture back by that angle onto a white page.
#   -Path in.png -Out out.png -Angle <degrees, as the OCR reported them>
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [Parameter(Mandatory = $true)][string]$Out,
    [Parameter(Mandatory = $true)][double]$Angle
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$src = [System.Drawing.Image]::FromFile((Resolve-Path $Path).Path)
try {
    $rad = [Math]::Abs($Angle) * [Math]::PI / 180
    $w = [int][Math]::Ceiling($src.Width * [Math]::Cos($rad) + $src.Height * [Math]::Sin($rad))
    $h = [int][Math]::Ceiling($src.Width * [Math]::Sin($rad) + $src.Height * [Math]::Cos($rad))
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.Clear([System.Drawing.Color]::White)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.TranslateTransform($w / 2, $h / 2)
        $g.RotateTransform(-$Angle)
        $g.DrawImage($src, [int](-$src.Width / 2), [int](-$src.Height / 2), $src.Width, $src.Height)
    } finally { $g.Dispose() }
    $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
} finally { $src.Dispose() }
