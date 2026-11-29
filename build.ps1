<#
.SYNOPSIS
    Builds the WindowBouncer Native AOT executable.

.DESCRIPTION
    The application icon is rendered at build time with System.Drawing, so the repository stays
    purely textual and the .ico never has to be committed. After the icon is written the project
    is published with Native AOT for win-x64.
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Output = 'artifacts'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $root

try {
    if (-not (Test-Path -LiteralPath 'Assets')) {
        New-Item -ItemType Directory -Path 'Assets' | Out-Null
    }

    Add-Type -AssemblyName System.Drawing

    $sizes = @(16, 32, 48, 64, 128, 256)
    $frames = @()

    foreach ($size in $sizes) {
        $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.Clear([System.Drawing.Color]::Transparent)

        # Rounded dark tile.
        $edge = [single]([Math]::Max(1.0, $size * 0.2))
        $rect = New-Object System.Drawing.RectangleF(0.5, 0.5, ($size - 1), ($size - 1))
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = $edge * 2
        $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
        $path.AddArc(($rect.Right - $d), $rect.Y, $d, $d, 270, 90)
        $path.AddArc(($rect.Right - $d), ($rect.Bottom - $d), $d, $d, 0, 90)
        $path.AddArc($rect.X, ($rect.Bottom - $d), $d, $d, 90, 90)
        $path.CloseFigure()

        $background = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 22, 26, 36))
        $graphics.FillPath($background, $path)

        # Motion trail.
        $trail = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(170, 96, 200, 255), [single]($size * 0.07))
        $graphics.DrawArc($trail, [single]($size * 0.10), [single]($size * 0.24), [single]($size * 0.70), [single]($size * 0.62), 150, 110)

        # Bouncing ball.
        $ball = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 255, 176, 32))
        $graphics.FillEllipse($ball, [single]($size * 0.52), [single]($size * 0.30), [single]($size * 0.32), [single]($size * 0.32))

        $graphics.Dispose()
        $background.Dispose()
        $trail.Dispose()
        $ball.Dispose()
        $path.Dispose()

        $stream = New-Object System.IO.MemoryStream
        $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        $frames += , @($size, $stream.ToArray())
        $stream.Dispose()
        $bitmap.Dispose()
    }

    # ICO container with one PNG frame per size.
    $output = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($output)
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)

    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $size = $frame[0]
        $data = $frame[1]
        $dimension = if ($size -ge 256) { 0 } else { $size }
        $writer.Write([byte]$dimension)
        $writer.Write([byte]$dimension)
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$data.Length)
        $writer.Write([uint32]$offset)
        $offset += $data.Length
    }

    foreach ($frame in $frames) {
        $writer.Write($frame[1])
    }

    $writer.Flush()
    [System.IO.File]::WriteAllBytes((Join-Path $root 'Assets\windowbouncer.ico'), $output.ToArray())
    $writer.Dispose()
    $output.Dispose()
    Write-Host 'Icon rendered: Assets\windowbouncer.ico'

    dotnet publish -c $Configuration -r win-x64 -o $Output
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    Write-Host "Executable: $(Join-Path $root "$Output\WindowBouncer.exe")"
}
finally {
    Pop-Location
}
