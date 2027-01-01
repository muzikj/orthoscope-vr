@echo off

setlocal DisableDelayedExpansion
chcp 65001 >nul

:: ============================================================
::  SETTINGS - Change these values as needed
:: ============================================================
set "SOURCE_FOLDER=Export"
set "OUTPUT_FOLDER=Sheets"

:: 1 = enabled, 0 = disabled
set "MAKE_FULL_MASTER=0"
set "MAKE_COMPACT_SHEETS=1"

:: Full Master Sheet (a singular sheet, more readable/larger icons, less downsampling on Inkscape native 2048px renders)
set "MASTER_FILE=Master_Contact_Sheet_Full.png"
set "MASTER_COLUMNS=10"
set "MASTER_ICON_SIZE=512"

:: Compact Auto-Split Sheets (auto-calculated grid to stay <= COMPACT_MAX_DIM)
set "COMPACT_FILE_PREFIX=Compact_Contact_Sheet"
set "COMPACT_MAX_DIM=1500"
set "COMPACT_ICON_SIZE=256"

:: Theme Colors (XR Dark Panel)
set "BG_HEX=#1E2224"
set "CELL_HEX=#24292C"
set "BORDER_HEX=#323A3F"
set "LABEL_HEX=#D8F4F8"
set "ACCENT_HEX=#7CEAF8"
set "HEADER_TITLE=OrthoScope VR – ScanModule – UI Overhaul"
:: ============================================================

pushd "%~dp0"

set "BAT_PATH=%~f0"
set "WORK_DIR=%CD%"

echo ============================================================
echo  Contact Sheet Builder (Full Master + Compact Auto-Split)
echo ============================================================
echo  Source folder : %WORK_DIR%\%SOURCE_FOLDER%
echo  Output folder : %WORK_DIR%\%OUTPUT_FOLDER%
if "%MAKE_FULL_MASTER%"=="1" echo  Full master   : %MASTER_FILE% (%MASTER_COLUMNS% cols, %MASTER_ICON_SIZE%px tiles)
if "%MAKE_COMPACT_SHEETS%"=="1" echo  Compact parts : %COMPACT_FILE_PREFIX%_*.png (max %COMPACT_MAX_DIM%x%COMPACT_MAX_DIM%px, %COMPACT_ICON_SIZE%px tiles)
echo  Background    : %BG_HEX%
echo ============================================================
echo.

powershell -NoProfile -ExecutionPolicy Bypass -Command "$raw = Get-Content -LiteralPath $env:BAT_PATH -Raw -Encoding UTF8; $parts = $raw -split '(?m)^:PS_SCRIPT\r?$', 2; if ($parts.Count -lt 2) { Write-Host '[ERROR] Internal script marker not found.'; exit 1 }; Invoke-Expression $parts[1]"
set "PS_EXIT=%ERRORLEVEL%"

echo.
if not "%PS_EXIT%"=="0" (
    echo [FAILED] Contact sheet generation exited with code %PS_EXIT%.
)
popd
pause
endlocal
exit /b %PS_EXIT%

:PS_SCRIPT
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$workDir     = $env:WORK_DIR
$sourceDir   = Join-Path $workDir $env:SOURCE_FOLDER
$outDir      = Join-Path $workDir $env:OUTPUT_FOLDER
$makeMaster  = ($env:MAKE_FULL_MASTER -eq '1')
$makeCompact      = ($env:MAKE_COMPACT_SHEETS -eq '1')
$masterName  = $env:MASTER_FILE
$compactPrefix    = $env:COMPACT_FILE_PREFIX
$headerTitle = $env:HEADER_TITLE

if (-not (Test-Path -LiteralPath $sourceDir -PathType Container)) {
    Write-Host "[ERROR] Source folder not found: $sourceDir"
    Write-Host "Run your Inkscape SVG-to-PNG batch exporter first, or update SOURCE_FOLDER."
    exit 1
}

if (-not (Test-Path -LiteralPath $outDir -PathType Container)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

# Gather source PNGs (exclude generated sheets if SOURCE_FOLDER == OUTPUT_FOLDER)
$files = @(Get-ChildItem -LiteralPath $sourceDir -Filter '*.png' -File |
    Where-Object {
        $_.Name -ne $masterName -and
        $_.Name -notlike "${compactPrefix}_*.png" -and
        $_.Name -notlike "Master_Contact_Sheet*.png"
    } |
    Sort-Object Name)

if ($files.Count -eq 0) {
    Write-Host "[ERROR] No .png files found in: $sourceDir"
    Write-Host "Run your Inkscape SVG-to-PNG batch exporter first."
    exit 1
}

$bgColor     = [System.Drawing.ColorTranslator]::FromHtml($env:BG_HEX)
$cellColor   = [System.Drawing.ColorTranslator]::FromHtml($env:CELL_HEX)
$borderColor = [System.Drawing.ColorTranslator]::FromHtml($env:BORDER_HEX)
$labelColor  = [System.Drawing.ColorTranslator]::FromHtml($env:LABEL_HEX)
$accentColor = [System.Drawing.ColorTranslator]::FromHtml($env:ACCENT_HEX)

function Get-SheetMetrics([int]$iconSize) {
    $s = [Math]::Max(0.45, ($iconSize / 200.0))
    $cellPadX    = [Math]::Max(8,  [int][Math]::Round(14 * $s))
    $cellPadTop  = [Math]::Max(8,  [int][Math]::Round(12 * $s))
    $labelPadBot = [Math]::Max(4,  [int][Math]::Round(6  * $s))
    $labelHeight = [Math]::Max(22, [int][Math]::Round(34 * $s))
    $gap         = [Math]::Max(6,  [int][Math]::Round(10 * $s))
    $outerMargin = [Math]::Max(14, [int][Math]::Round(24 * $s))
    $headerH     = [Math]::Max(34, [int][Math]::Round(48 * $s))

    $headerPx    = [Math]::Max(12, [int][Math]::Round(17 * $s))
    $metaPx      = [Math]::Max(10, [int][Math]::Round(13 * $s))
    $labelLgPx   = [Math]::Max(10, [int][Math]::Round(14.5 * $s))
    $labelMdPx   = [Math]::Max(9,  [int][Math]::Round(12.5 * $s))
    $labelSmPx   = [Math]::Max(8,  [int][Math]::Round(10.5 * $s))
    $borderW     = [Math]::Max(1.0, [Math]::Round(1.0 * $s, 1))

    return @{
        Scale       = $s
        IconSize    = $iconSize
        CellPadX    = $cellPadX
        CellPadTop  = $cellPadTop
        LabelPadBot = $labelPadBot
        LabelHeight = $labelHeight
        CellW       = $iconSize + ($cellPadX * 2)
        CellH       = $iconSize + $cellPadTop + $labelHeight + $labelPadBot
        Gap         = $gap
        OuterMargin = $outerMargin
        HeaderH     = $headerH
        HeaderPx    = $headerPx
        MetaPx      = $metaPx
        LabelLgPx   = $labelLgPx
        LabelMdPx   = $labelMdPx
        LabelSmPx   = $labelSmPx
        BorderW     = $borderW
    }
}

function Render-ContactSheet(
    [System.IO.FileInfo[]]$batchFiles,
    [int]$cols,
    [int]$iconSize,
    [string]$outPath,
    [string]$titleText,
    [string]$metaText
) {
    $count = $batchFiles.Count
    $cols  = [Math]::Max(1, [Math]::Min($cols, $count))
    $rows  = [int][Math]::Ceiling($count / [double]$cols)
    $m     = Get-SheetMetrics $iconSize

    $totalW = ($m.OuterMargin * 2) + ($cols * $m.CellW) + (($cols - 1) * $m.Gap)
    $totalH = ($m.OuterMargin * 2) + $m.HeaderH + ($rows * $m.CellH) + (($rows - 1) * $m.Gap)

    $bmp         = New-Object System.Drawing.Bitmap($totalW, $totalH, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g           = [System.Drawing.Graphics]::FromImage($bmp)
    $cellBrush   = New-Object System.Drawing.SolidBrush($cellColor)
    $borderPen   = New-Object System.Drawing.Pen($borderColor, [float]$m.BorderW)
    $labelBrush  = New-Object System.Drawing.SolidBrush($labelColor)
    $accentBrush = New-Object System.Drawing.SolidBrush($accentColor)
    $headerFont  = New-Object System.Drawing.Font('Segoe UI', [float]$m.HeaderPx, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $metaFont    = New-Object System.Drawing.Font('Consolas', [float]$m.MetaPx, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $labelFontLg = New-Object System.Drawing.Font('Consolas', [float]$m.LabelLgPx, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $labelFontMd = New-Object System.Drawing.Font('Consolas', [float]$m.LabelMdPx, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
    $labelFontSm = New-Object System.Drawing.Font('Consolas', [float]$m.LabelSmPx, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)

    $sfCenter = New-Object System.Drawing.StringFormat
    $sfCenter.Alignment     = [System.Drawing.StringAlignment]::Center
    $sfCenter.LineAlignment = [System.Drawing.StringAlignment]::Center
    $sfCenter.Trimming      = [System.Drawing.StringTrimming]::EllipsisCharacter
    $sfCenter.FormatFlags   = [System.Drawing.StringFormatFlags]::NoWrap

    $sfRight = New-Object System.Drawing.StringFormat
    $sfRight.Alignment     = [System.Drawing.StringAlignment]::Far
    $sfRight.LineAlignment = [System.Drawing.StringAlignment]::Center

    $sfLeft = New-Object System.Drawing.StringFormat
    $sfLeft.Alignment     = [System.Drawing.StringAlignment]::Near
    $sfLeft.LineAlignment = [System.Drawing.StringAlignment]::Center

    try {
        $g.Clear($bgColor)
        $g.SmoothingMode      = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.InterpolationMode  = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode    = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.TextRenderingHint  = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit

        # Header bar
        $ruleOffset = [Math]::Max(8, [int][Math]::Round(10 * $m.Scale))
        $headerRect = New-Object System.Drawing.RectangleF($m.OuterMargin, $m.OuterMargin, ($totalW - ($m.OuterMargin * 2)), ($m.HeaderH - $ruleOffset))
        $g.DrawString($titleText, $headerFont, $labelBrush, $headerRect, $sfLeft)
        $g.DrawString($metaText, $metaFont, $accentBrush, $headerRect, $sfRight)
        $ruleY = $m.OuterMargin + $m.HeaderH - [int][Math]::Round(8 * $m.Scale)
        $g.DrawLine($borderPen, $m.OuterMargin, $ruleY, ($totalW - $m.OuterMargin), $ruleY)

        $startY = $m.OuterMargin + $m.HeaderH
        $textPad = [Math]::Max(6, [int][Math]::Round(8 * $m.Scale))
        $maxTextW = $m.CellW - ($textPad * 2)

        for ($i = 0; $i -lt $count; $i++) {
            $f   = $batchFiles[$i]
            $col = $i % $cols
            $row = [int][Math]::Floor($i / $cols)

            $x = $m.OuterMargin + ($col * ($m.CellW + $m.Gap))
            $y = $startY + ($row * ($m.CellH + $m.Gap))

            # Tile card
            $g.FillRectangle($cellBrush, $x, $y, $m.CellW, $m.CellH)
            $g.DrawRectangle($borderPen, $x, $y, ($m.CellW - 1), ($m.CellH - 1))

            # Icon image (aspect-fit inside iconSize x iconSize)
            $img = [System.Drawing.Image]::FromFile($f.FullName)
            try {
                $scale = [Math]::Min($iconSize / [double]$img.Width, $iconSize / [double]$img.Height)
                $dw = [int][Math]::Round($img.Width * $scale)
                $dh = [int][Math]::Round($img.Height * $scale)
                $dx = $x + $m.CellPadX + [int](($iconSize - $dw) / 2)
                $dy = $y + $m.CellPadTop + [int](($iconSize - $dh) / 2)
                $g.DrawImage($img, $dx, $dy, $dw, $dh)
            } finally {
                $img.Dispose()
            }

            # Auto-fit filename label across 3 scaled font tiers
            $label = $f.BaseName
            $useFont = $labelFontLg
            if ($g.MeasureString($label, $labelFontLg).Width -gt $maxTextW) {
                $useFont = $labelFontMd
                if ($g.MeasureString($label, $labelFontMd).Width -gt $maxTextW) {
                    $useFont = $labelFontSm
                }
            }

            $labelY = $y + $m.CellPadTop + $iconSize + [int][Math]::Round(3 * $m.Scale)
            $labelRect = New-Object System.Drawing.RectangleF(($x + $textPad), $labelY, $maxTextW, $m.LabelHeight)
            $g.DrawString($label, $useFont, $labelBrush, $labelRect, $sfCenter)
        }

        $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
        $fname = [System.IO.Path]::GetFileName($outPath)
        Write-Host ("  [OK] {0}  ({1} icons | {2}x{3} grid | {4}x{5} px)" -f $fname, $count, $cols, $rows, $totalW, $totalH)
    } finally {
        $sfLeft.Dispose()
        $sfRight.Dispose()
        $sfCenter.Dispose()
        $labelFontSm.Dispose()
        $labelFontMd.Dispose()
        $labelFontLg.Dispose()
        $metaFont.Dispose()
        $headerFont.Dispose()
        $accentBrush.Dispose()
        $labelBrush.Dispose()
        $borderPen.Dispose()
        $cellBrush.Dispose()
        $g.Dispose()
        $bmp.Dispose()
    }
}

$totalCount = $files.Count
Write-Host "Found $totalCount PNG file(s) in '$($env:SOURCE_FOLDER)\'."
Write-Host ""

# 1) Full Master Contact Sheet (big 1:1 human QA size)
if ($makeMaster) {
    $masterCols = [Math]::Max(1, [int]$env:MASTER_COLUMNS)
    $masterSize = [Math]::Max(64, [int]$env:MASTER_ICON_SIZE)
    $masterPath = Join-Path $outDir $masterName
    $effCols    = [Math]::Min($masterCols, $totalCount)
    $effRows    = [int][Math]::Ceiling($totalCount / [double]$effCols)
    $meta       = "$totalCount icons  |  ${effCols}x${effRows} grid  |  ${masterSize}px tiles  |  BG $($env:BG_HEX)"
    Write-Host "Building Full Master Sheet..."
    Render-ContactSheet -batchFiles $files -cols $masterCols -iconSize $masterSize -outPath $masterPath -titleText "$headerTitle - Full Master" -metaText $meta
    Write-Host ""
}

# 2) Compact Auto-Split Contact Sheets (fit strictly within COMPACT_MAX_DIM x COMPACT_MAX_DIM)
if ($makeCompact) {
    # Clean stale split sheets so old sheet counts never linger
    Get-ChildItem -LiteralPath $outDir -Filter "${compactPrefix}_*.png" -File -ErrorAction SilentlyContinue | Remove-Item -Force

    $compactMaxDim  = [Math]::Max(512, [int]$env:COMPACT_MAX_DIM)
    $compactSize    = [Math]::Max(64,  [int]$env:COMPACT_ICON_SIZE)
    $compactM       = Get-SheetMetrics $compactSize

    $availW    = $compactMaxDim - ($compactM.OuterMargin * 2)
    $availH    = $compactMaxDim - ($compactM.OuterMargin * 2) - $compactM.HeaderH
    $compactCols    = [Math]::Max(1, [int][Math]::Floor(($availW + $compactM.Gap) / ($compactM.CellW + $compactM.Gap)))
    $compactRows    = [Math]::Max(1, [int][Math]::Floor(($availH + $compactM.Gap) / ($compactM.CellH + $compactM.Gap)))
    $perSheet  = $compactCols * $compactRows
    $numSheets = [int][Math]::Ceiling($totalCount / [double]$perSheet)

    Write-Host "Building $numSheets Compact Sheet(s) (max ${compactCols}x${compactRows} = $perSheet icons/sheet within ${compactMaxDim}x${compactMaxDim}px)..."

    for ($sIdx = 0; $sIdx -lt $numSheets; $sIdx++) {
        $start = $sIdx * $perSheet
        $end   = [Math]::Min($totalCount - 1, $start + $perSheet - 1)
        $chunk = @($files[$start..$end])
        $num   = ($sIdx + 1).ToString('00')
        $tot   = $numSheets.ToString('00')
        $compactFileName = "${compactPrefix}_${num}_of_${tot}.png"
        $compactOutPath  = Join-Path $outDir $compactFileName

        $firstLabel = $chunk[0].BaseName
        $lastLabel  = $chunk[$chunk.Count - 1].BaseName
        $title      = "$headerTitle - Sheet $num/$tot"
        $meta       = "$($chunk.Count) icons ($($start + 1)-$($end + 1) of $totalCount)  |  ${compactSize}px tiles  |  BG $($env:BG_HEX)"

        Render-ContactSheet -batchFiles $chunk -cols $compactCols -iconSize $compactSize -outPath $compactOutPath -titleText $title -metaText $meta
    }
}

Write-Host ""
Write-Host "Done! All sheets saved in: $outDir"
