# 编译 aliangTools。-StageDir 生成独立测试版，默认验证编译后再替换正式 EXE。
param([string]$StageDir)
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$root = Split-Path -Parent $src
$stage = -not [string]::IsNullOrWhiteSpace($StageDir)
$targetDir = if ($stage) { [IO.Path]::GetFullPath($StageDir) } else { $root }
[IO.Directory]::CreateDirectory($targetDir) | Out-Null
$exe = Join-Path $targetDir 'aliangTools.exe'
$pending = Join-Path $targetDir ('aliangTools.build-' + [guid]::NewGuid().ToString('N') + '.exe')

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $csc)) { throw '找不到 .NET Framework 4 的编译器 csc.exe。' }

function Assert-WindowClosed {
    $running = Get-Process -Name 'aliangTools' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
    if ($running | Where-Object { $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle -like 'aliangTools*' }) {
        throw '请先关掉正在运行的 aliangTools 窗口。'
    }
}

$restart = $false
try {
    Assert-WindowClosed
    $files = @(Get-ChildItem -LiteralPath $src -Filter '*.cs' | ForEach-Object { $_.FullName })
    $cscArgs = @(
        '/nologo', '/target:winexe', '/optimize+', '/codepage:65001', '/utf8output',
        "/out:$pending",
        "/win32icon:$(Join-Path $src 'app.ico')",
        "/win32manifest:$(Join-Path $src 'app.manifest')",
        "/resource:$(Join-Path $src 'app.ico'),App.ico",
        '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:Microsoft.CSharp.dll', '/r:System.Core.dll', '/r:System.Xml.dll', '/r:System.Web.Extensions.dll'
        "/lib:$(Join-Path (Split-Path $csc) 'WPF')", '/r:WindowsBase.dll', '/r:PresentationCore.dll', '/r:PresentationFramework.dll', '/r:System.Xaml.dll', '/r:UIAutomationClient.dll', '/r:UIAutomationTypes.dll'
    ) + $files
    # 仅本机正式版可嵌入本地脚本，所有独立构建都排除脚本。
    $localScript = Join-Path $src '脚本/monitor_zl.py'
    if (-not $stage -and (Test-Path -LiteralPath $localScript -PathType Leaf)) {
        $cscArgs += "/resource:$localScript,Scripts.monitor_zl.py"
    }
    & $csc @cscArgs
    if ($LASTEXITCODE -ne 0) { throw '编译失败，详见上方错误。' }

    Assert-WindowClosed
    if (-not $stage -and (Test-Path -LiteralPath $exe)) {
        $p = Start-Process -FilePath $exe -ArgumentList '--quit-background' -WindowStyle Hidden -PassThru -Wait
        $restart = ($p.ExitCode -eq 0)
        foreach ($proc in @(Get-Process -Name 'aliangTools' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) {
            if (-not $proc.WaitForExit(7000)) { throw 'aliangTools 仍在运行，暂时无法替换。' }
        }
    }

    if (Test-Path -LiteralPath $exe) { [IO.File]::Replace($pending, $exe, [NullString]::Value) }
    else { [IO.File]::Move($pending, $exe) }
    Write-Host "[√] 已生成 $exe" -ForegroundColor Green
}
finally {
    if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
    if ($restart) {
        $p = Start-Process -FilePath $exe -ArgumentList '--apply' -WindowStyle Hidden -PassThru -Wait
        if ($p.ExitCode -ne 0) { throw '后台设置应用失败，详见运行记录。' }
        Write-Host '[√] 后台已重新启动' -ForegroundColor Green
    }
}

