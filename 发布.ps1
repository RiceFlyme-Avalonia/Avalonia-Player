<#
.SYNOPSIS
    媒体播放器（Avalonia + FFmpeg）一键测试 / 发布 / 压缩，三参数对齐工具箱发布脚本。

.DESCRIPTION
    -Debug    快速测试：结束残留进程 → 清理 bin\Debug → Debug 干净重建 → 冒烟驻留。
    -Publish  发布 exe：Release 自包含单文件到桌面【媒体播放器】
              → 生成干净 config（重置本地目录、不带图片缓存）→ 剔除 pdb → 冒烟驻留。
    -Compress 极限压缩：桌面【媒体播放器】→ 桌面 .7z + 镜像转移到
              D:\SoftwareDir\其它套装\媒体播放器（不覆盖目标已有 settings.json）。

    FFmpeg 原生共享库（avcodec/avformat/avutil/swresample/swscale）不嵌入单文件，
    随 exe 同级保留，绿色部署。图片缓存 config\cache 与字体缓存 config\fonts 均为
    运行时再生（启动时提取/下载），发布与压缩均不随包携带。

.PARAMETER Runtime
    发布目标运行时标识，默认 win-x64（可选 win-x86 / win-arm64）。

.PARAMETER FrameworkDependent
    框架依赖发布（默认自包含）：体积小，但目标机需已安装 .NET 10 桌面运行时。

.PARAMETER NoTrim
    关闭 IL 裁剪（默认开启）。解码已迁到 FFmpeg，NAudio 仅波形输出；裁剪根已覆盖
    TagLib/NAudio/绑定模型。仅在真机发现类型被误删时用此参数回退。

.PARAMETER Trim
    显式开启 IL 裁剪（默认即开启，此参数为兼容旧调用保留）。

.PARAMETER NoCopyConfig
    Publish 跳过干净 config 生成（默认会在发布目录生成重置本地目录后的 settings.json）。

.PARAMETER NoRun
    Publish 只发布与校验，不启动发布 exe。

.PARAMETER NoKill
    不结束同名残留进程（默认发布/压缩前会清理占用产物目录的旧进程）。

.PARAMETER WaitSeconds
    Publish 启动 exe 的存活判定等待秒数，默认 3（判定后进程常驻不关闭）。

.PARAMETER Version
    可选版本号（示例 1.0.9 或 v1.0.9），搭配 -Debug / -Publish 生效：
    回写程序集版本（csproj <Version>）并同步状态栏版本标签；不传则保持现有版本号。

.PARAMETER CopyExe
    仅复制 exe：结束同名残留进程后跳过压缩，只把桌面发布文件夹里的单个 exe
    覆盖到 D:\SoftwareDir\其它套装\媒体播放器 同名 exe（不清空、不同步目录其他内容）。

.EXAMPLE
    pwsh -File .\发布.ps1 -Debug
    干净重建 Debug 并启动驻留。

.EXAMPLE
    pwsh -File .\发布.ps1 -Publish
    自包含单文件发布到桌面【媒体播放器】并启动常驻。

.EXAMPLE
    pwsh -File .\发布.ps1 -Publish -FrameworkDependent
    框架依赖单文件发布（目标机需 .NET 10 运行时）。

.EXAMPLE
    pwsh -File .\发布.ps1 -Compress
    把桌面发布目录极限压缩为 .7z 并镜像转移到其它套装目录。
#>

param(
    [switch]$Debug,
    [switch]$Publish,
    [switch]$Compress,
    [switch]$CopyExe,
    [string]$Version,
    [string]$Runtime = 'win-x64',
    [switch]$FrameworkDependent,
    [switch]$NoTrim,
    [switch]$Trim,
    [switch]$NoCopyConfig,
    [switch]$NoRun,
    [switch]$NoKill,
    [int]$WaitSeconds = 3
)

$ErrorActionPreference = 'Stop'

# 控制台输出统一按 UTF-8 解码：配合 7z 的 -sccUTF-8，避免中文路径/文件名在 GBK 主机下乱码
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$OutputEncoding = [System.Text.Encoding]::UTF8

# ---------- 路径常量（工程位置变化时改这里） ----------
$SdkRoot    = 'D:\SoftwareDir\补丁驱动\DotnetSDK'
$ProjectDir = 'D:\ToolBox\媒体播放器'
$Csproj     = Join-Path $ProjectDir 'Player.csproj'
$SrcConfig  = Join-Path $ProjectDir 'config'
$Desktop    = [Environment]::GetFolderPath('Desktop')
$AppName    = '媒体播放器'
$PublishDir = Join-Path $Desktop $AppName
$PublishExe = 'Player.exe'
$DebugExe   = Join-Path $ProjectDir 'bin\Debug\net10.0-windows\Player.exe'
$DebugDir   = Join-Path $ProjectDir 'bin\Debug'
$PublishLog = Join-Path $env:TEMP 'player_publish.log'
$SevenZip   = 'C:\Program Files\7-Zip\7z.exe'
$PackDir    = 'D:\SoftwareDir\其它套装'
$PackFile   = Join-Path $Desktop "$AppName.7z"
$TargetDir  = Join-Path $PackDir $AppName

# 残留进程名：单实例/后台隐藏运行时按名清理，避免旧进程占用产物目录与原生库
$ProcessNames = @('Player', 'PlayerAvalonia')

# ---------- 环境：定位 dotnet ----------
$env:DOTNET_ROOT = $SdkRoot
$env:PATH = "$SdkRoot;$env:PATH"

# ---------- 编码统一为 UTF-8：PS 5.1 重定向原生进程(dotnet)默认按 GBK 解码会乱码，
# 显式设置控制台/管道编码，保证 5.1 与 pwsh7 捕获的中文一致 ----------
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$OutputEncoding = [Text.Encoding]::UTF8
try { $env:DOTNET_CLI_UI_LANGUAGE = 'zh-Hans' } catch {}

function Write-Step([string]$msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }

# ---------- 前置：结束残留进程（轮询确认退出，释放可能占用的 exe / 原生库文件） ----------
function Stop-StaleProcesses {
    foreach ($name in $ProcessNames) {
        Get-Process -Name $name -ErrorAction SilentlyContinue |
            Stop-Process -Force -ErrorAction SilentlyContinue
    }
    # 轮询最多 5 秒等待进程完全退出与句柄释放
    for ($i = 0; $i -lt 10; $i++) {
        Start-Sleep -Milliseconds 500
        $left = foreach ($name in $ProcessNames) { Get-Process -Name $name -ErrorAction SilentlyContinue }
        if (-not $left) { return }
    }
    # 仍有残留则再强杀一次，忽略访问拒绝/已退出
    foreach ($name in $ProcessNames) {
        Get-Process -Name $name -ErrorAction SilentlyContinue |
            Stop-Process -Force -ErrorAction SilentlyContinue
    }
}

# ---------- 覆盖套装 exe 前自动备份旧版（备份一律保留，不清理） ----------
function Backup-CurrentExe {
    $targetExe = Join-Path $TargetDir $PublishExe
    if (-not (Test-Path -LiteralPath $targetExe)) { return }

    $backupDir = Join-Path $TargetDir 'backup'
    New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

    # 备份名必须反映“被备份旧 exe”的真实版本：-Version 已在 Publish 阶段把 csproj 升到新版本，
    # 若直接读 csproj，会把旧 exe 误标成新版本号；优先读目标 exe 的产品版本，读不到再回退 csproj。
    $ver = $null
    try {
        $vi = (Get-Item -LiteralPath $targetExe).VersionInfo
        if (-not [string]::IsNullOrWhiteSpace($vi.ProductVersion)) {
            $ver = ($vi.ProductVersion -split '\+')[0].Trim()
        }
        elseif (-not [string]::IsNullOrWhiteSpace($vi.FileVersion)) {
            $ver = $vi.FileVersion.Trim()
        }
    } catch { $ver = $null }
    if ([string]::IsNullOrWhiteSpace($ver)) {
        $projText = [IO.File]::ReadAllText($Csproj, [Text.Encoding]::UTF8)
        if ($projText -match '<Version>([^<]+)</Version>') { $ver = $matches[1] }
    }
    if ([string]::IsNullOrWhiteSpace($ver)) { $ver = '0.0.0' }

    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $base = [IO.Path]::GetFileNameWithoutExtension($PublishExe)
    $bakPath = Join-Path $backupDir ("{0}_v{1}_{2}.exe" -f $base, $ver, $stamp)
    Copy-Item -LiteralPath $targetExe -Destination $bakPath -Force
    Write-Host "  已备份旧版：$bakPath" -ForegroundColor DarkGray
}

# ---------- 版本号同步：-Version 传入后回写程序集版本(csproj)与状态栏 UI 版本标签 ----------
function Set-AppVersion {
    param([string]$Raw)
    $v = ($Raw.Trim() -replace '^[vV]', '')
    if ($v -notmatch '^\d+(\.\d+){1,3}$') {
        throw "版本号格式无效：$Raw（示例：1.0.9 或 v1.0.9）"
    }
    $script:VerPlain = $v
    $script:VerTag  = "v$v"
    $utf8 = New-Object System.Text.UTF8Encoding($false)

    # 1) 程序集版本：回写 csproj <Version>
    $projText = [IO.File]::ReadAllText($Csproj, [Text.Encoding]::UTF8)
    $projText = [Text.RegularExpressions.Regex]::Replace(
        $projText, '<Version>[^<]*</Version>', "<Version>$v</Version>")
    [IO.File]::WriteAllText($Csproj, $projText, $utf8)

    # 2) 状态栏标签：axaml 中 VerLabel 元素（Name 与 Text 可能跨行）的 Text="v..."
    $axaml = Join-Path $ProjectDir 'Views\MainWindow.axaml'
    $txt = [IO.File]::ReadAllText($axaml, [Text.Encoding]::UTF8)
    $txt = [Text.RegularExpressions.Regex]::Replace(
        $txt, '(x:Name="VerLabel"[\s\S]*?Text=")v[^"]*(")', "`${1}$script:VerTag`${2}")
    [IO.File]::WriteAllText($axaml, $txt, $utf8)

    if ($txt -notmatch [regex]::Escape("Text=`"$script:VerTag`"")) {
        throw '未在 axaml 命中 VerLabel 版本标签，版本号未同步到状态栏'
    }
    Write-Host "版本号已同步：$script:VerTag（程序集 $v）" -ForegroundColor DarkCyan
}

# ---------- 生成干净 config：保留源设置偏好，重置开发机测试目录，不预置图片缓存 ----------
function New-CleanConfig {
    $dstConfig = Join-Path $PublishDir 'config'
    New-Item -ItemType Directory -Force -Path $dstConfig | Out-Null

    $srcSettings = Join-Path $SrcConfig 'settings.json'
    if (-not (Test-Path -LiteralPath $srcSettings)) { throw "找不到源 settings.json：$srcSettings" }

    # 显式按 UTF-8 读取：PS 5.1 的 Get-Content 对无 BOM 文件默认按 GBK 解码会导致中文乱码、
    # ConvertFrom-Json 解析失败；用 .NET 方法强制 UTF-8，5.1 与 pwsh7 行为一致
    $obj = [IO.File]::ReadAllText($srcSettings, [Text.Encoding]::UTF8) | ConvertFrom-Json
    # 出厂不预置扫描目录（原指向开发机 test-audio），用户在设置页自行选择；空值程序走空列表不崩溃
    # 兼容空设置对象：属性不存在时先补充备注属性，避免给 PSCustomObject 未知属性赋值抛错
    $section = $obj.'播放器设置'
    if ($section.PSObject.Properties.Name -contains '本地目录') {
        $section.'本地目录' = ''
    }
    else {
        $section | Add-Member -NotePropertyName '本地目录' -NotePropertyValue ''
    }
    $json = $obj | ConvertTo-Json -Depth 5

    # 程序按 UTF-8 无 BOM 读取，保持口径一致
    $enc = New-Object System.Text.UTF8Encoding($false)
    $settingsDst = Join-Path $dstConfig 'settings.json'
    [IO.File]::WriteAllText($settingsDst, $json, $enc)

    # 写入后立即回读验证，防止出现空 config（文件被占用/拦截时明确报错而非静默）
    if (-not (Test-Path -LiteralPath $settingsDst) -or (Get-Item -LiteralPath $settingsDst).Length -eq 0) {
        throw "settings.json 写入失败或为空：$settingsDst"
    }

    # 字体下载源直链清单随发布 config 一并带出（缺失字体启动下载用）
    $srcFontSources = Join-Path $SrcConfig 'font-sources.json'
    if (Test-Path -LiteralPath $srcFontSources) {
        Copy-Item -LiteralPath $srcFontSources -Destination (Join-Path $dstConfig 'font-sources.json') -Force
    }
}

# ---------- 剔除 pdb：原生资产包(Skia/HarfBuzz)随 dll 带 pdb，发布目录需清除。
# 带重试应对文件占用，删除后回读验证；不再静默吞错，残留即报错。顺带清理崩溃日志。 ----------
function Remove-PdbArtifacts {
    param([string]$Root = $PublishDir)

    # 崩溃日志 crash.log 仅在启动失败时生成，不属于交付产物，存在即清除
    $crashLog = Join-Path $Root 'crash.log'
    if (Test-Path -LiteralPath $crashLog) { Remove-Item -LiteralPath $crashLog -Force }

    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $pdbFiles = Get-ChildItem -LiteralPath $Root -Recurse -Filter '*.pdb' -ErrorAction SilentlyContinue
        if (-not $pdbFiles) { return }
        foreach ($f in $pdbFiles) {
            try {
                Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop
            }
            catch {
                Write-Host "删除 pdb 失败(第 $attempt 次)：$($f.Name) — $($_.Exception.Message)" -ForegroundColor Yellow
            }
        }
        Start-Sleep -Milliseconds 400
    }

    # 最终验证：仍有 pdb 则明确报错，不把带符号的产物交付出去
    $left = Get-ChildItem -LiteralPath $Root -Recurse -Filter '*.pdb' -ErrorAction SilentlyContinue
    if ($left) {
        throw "仍有 pdb 未删除：$(($left | ForEach-Object { $_.Name }) -join ', ')"
    }
}

# ---------- 清理本地字体缓存：config\fonts 为运行期再生副本（启动时从系统字体目录提取，
# 缺失时按直链下载），不属于交付产物；随包携带会多出约 35MB，发布/压缩前统一剔除。 ----------
function Remove-FontCache {
    param([string]$Root = $PublishDir)
    $fontsDir = Join-Path $Root 'config\fonts'
    if (Test-Path -LiteralPath $fontsDir) {
        Write-Host '剔除本地字体缓存 config\fonts' -ForegroundColor DarkGray
        Remove-Item -LiteralPath $fontsDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ===== 无参数：用法 =====
if (-not $Debug -and -not $Publish -and -not $Compress -and -not $CopyExe) {
    Write-Host '用法：' -ForegroundColor Yellow
    Write-Host '  pwsh .\发布.ps1 -Debug      # 快速测试（清理 bin\Debug→Debug 干净重建→冒烟驻留）'
    Write-Host '  pwsh .\发布.ps1 -Publish    # 发布（Release 自包含单文件→桌面【媒体播放器】→冒烟驻留）'
    Write-Host '  pwsh .\发布.ps1 -Compress   # 极限压缩桌面发布目录到桌面 .7z + 转移到 D:\SoftwareDir\其它套装\'
    Write-Host '  pwsh .\发布.ps1 -CopyExe    # 仅复制 exe（结束进程→跳过压缩→覆盖套装目录同名 exe，不同步其他文件）'
    Write-Host '  版本号：搭配 -Debug/-Publish 加 -Version 1.0.9（或 v1.0.9），同步程序集版本与状态栏版本' -ForegroundColor DarkGray
    Write-Host '可选：-Runtime win-x86|win-arm64  -FrameworkDependent  -Trim  -NoCopyConfig  -NoRun  -NoKill' -ForegroundColor DarkGray
    exit 0
}

# ===== -Debug 快速测试 =====
if ($Debug) {
    if ($Version) { Set-AppVersion -Raw $Version }
    if (-not $NoKill) { Stop-StaleProcesses }

    Write-Step '清理 Debug 输出文件夹'
    if (Test-Path -LiteralPath $DebugDir) {
        Remove-Item -LiteralPath $DebugDir -Recurse -Force
    }

    Write-Step '编译 Debug（干净重建）'
    & dotnet build $Csproj -c Debug --no-incremental --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet build 退出码 $LASTEXITCODE" }

    if (-not (Test-Path -LiteralPath $DebugExe)) { throw "找不到 Debug exe：$DebugExe" }

    Write-Step "冒烟驻留 $DebugExe"
    Start-Process -FilePath $DebugExe
    Write-Host '完成。' -ForegroundColor Green
    exit 0
}

# ===== -Publish 发布 =====
if ($Publish) {
    if ($Version) { Set-AppVersion -Raw $Version }
    if (-not $NoKill) { Stop-StaleProcesses }

    # ---------- 前置：清理桌面发布文件夹（删除失败重试一次，等待占用句柄释放） ----------
    if (Test-Path -LiteralPath $PublishDir) {
        Remove-Item -LiteralPath $PublishDir -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $PublishDir) {
            Start-Sleep -Milliseconds 500
            Remove-Item -LiteralPath $PublishDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    New-Item -ItemType Directory -Path $PublishDir -Force | Out-Null

    # ---------- 组装发布参数 ----------
    $publishArgs = @(
        'publish', $Csproj,
        '-c', 'Release',
        '-r', $Runtime,
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugSymbols=false',
        '-p:DebugType=none',
        '-o', $PublishDir
    )
    if ($FrameworkDependent) { $publishArgs += '--self-contained', 'false' }
    else { $publishArgs += '--self-contained', 'true' }
    # IL 裁剪默认开启：音频解码已迁到 FFmpeg，NAudio 仅做 WaveOut 波形输出；
    # 裁剪根已保护 TagLibSharp、NAudio 输出程序集与本工程反射绑定模型。
    # -NoTrim 回退为不裁剪；-Trim 为兼容旧调用的显式开启别名。
    $trimmed = -not $NoTrim
    if ($Trim) { $trimmed = $true }
    if ($trimmed) { $publishArgs += '-p:PublishTrimmed=true' }

    # ---------- 单文件发布 ----------
    $mode = if ($FrameworkDependent) { '框架依赖' } else { '自包含' }
    $trimNote = if ($trimmed) { '，已裁剪' } else { '，完整运行时' }
    Write-Step "Release 单文件发布（$mode，runtime $Runtime$trimNote）"
    & dotnet @publishArgs > $PublishLog 2>&1
    $code = $LASTEXITCODE

    $errors  = Select-String -Path $PublishLog -Pattern 'error CS|error IL'
    $summary = Select-String -Path $PublishLog -Pattern '个错误|个警告'

    if ($summary) { $summary | ForEach-Object { Write-Host $_.Line } }
    if ($errors) {
        Write-Host "`n发布错误：" -ForegroundColor Red
        $errors | ForEach-Object { Write-Host $_.Line -ForegroundColor Red }
        exit 1
    }
    if ($code -ne 0) {
        Write-Host "`ndotnet publish 退出码 $code" -ForegroundColor Red
        Get-Content $PublishLog -Tail 15
        exit 1
    }

    # ---------- 生成干净 config（重置本地目录、不带缓存） ----------
    if (-not $NoCopyConfig) {
        Write-Step '生成干净 config'
        New-CleanConfig
    }

    # ---------- 产物校验 ----------
    $exe = Join-Path $PublishDir $PublishExe
    if (-not (Test-Path -LiteralPath $exe)) {
        Write-Host "`n缺少发布 exe：$exe" -ForegroundColor Red
        exit 1
    }

    # 剔除调试符号 pdb（带重试 + 残留验证，不静默吞错）
    Write-Step '剔除 pdb 调试符号'
    Remove-PdbArtifacts -Root $PublishDir

    # 输出体积统计（exe 单文件 + 整个发布目录）
    $exeSize = (Get-Item -LiteralPath $exe).Length / 1MB
    $dirSize = ((Get-ChildItem -LiteralPath $PublishDir -Recurse -File |
        Measure-Object -Property Length -Sum).Sum) / 1MB
    Write-Host ("`nexe 体积：{0:N2} MB    发布目录合计：{1:N2} MB" -f $exeSize, $dirSize) -ForegroundColor Green
    Write-Host "发布目录：$PublishDir" -ForegroundColor Cyan

    # ---------- 启动冒烟（常驻保留） ----------
    if ($NoRun) { exit 0 }

    Write-Step "启动发布 exe（等待 $WaitSeconds 秒判定，窗口常驻保留）"
    $proc = Start-Process -FilePath $exe -WorkingDirectory $PublishDir -PassThru

    Start-Sleep -Seconds $WaitSeconds

    $alive = Get-Process -Id $proc.Id -ErrorAction SilentlyContinue
    if ($alive) {
        Write-Host "进程存活：PID $($proc.Id)，窗口常驻保留。" -ForegroundColor Green
    }
    else {
        Write-Host '进程未存活（启动即退出或崩溃）。' -ForegroundColor Red
        exit 2
    }

    # 启动后最终交付校验：单文件自解压可能释放文件，确认无 pdb 且 settings.json 仍在
    $finalPdb = Get-ChildItem -LiteralPath $PublishDir -Recurse -Filter '*.pdb' -ErrorAction SilentlyContinue
    if ($finalPdb) { throw "冒烟启动后出现 pdb：$(($finalPdb | ForEach-Object { $_.Name }) -join ', ')" }
    if (-not (Test-Path -LiteralPath (Join-Path $PublishDir 'config\settings.json'))) {
        throw '冒烟启动后 config\settings.json 丢失'
    }

    # 冒烟启动会把系统字体提取到 config\fonts；交付前剔除这份可再生缓存，避免随包携带约 35MB
    Remove-FontCache

    Write-Host '交付校验通过：无 pdb、无字体缓存，config\settings.json 就位。' -ForegroundColor Green

    Write-Host "`n发布完成。" -ForegroundColor Green
    exit 0
}

# ===== -CopyExe 仅复制 exe（结束进程 → 跳过压缩 → 覆盖套装目录同名 exe，不同步其他文件） =====
if ($CopyExe) {
    Stop-StaleProcesses

    $srcExe = Join-Path $PublishDir $PublishExe
    if (-not (Test-Path -LiteralPath $srcExe)) {
        throw "桌面发布文件夹缺少 exe：$srcExe，请先执行 -Publish"
    }
    if (-not (Test-Path -LiteralPath $TargetDir)) {
        New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
    }
    $dstExe = Join-Path $TargetDir $PublishExe
    Backup-CurrentExe
    Write-Step "仅复制 exe：$srcExe -> $dstExe（不压缩、不同步其他文件）"
    Copy-Item -LiteralPath $srcExe -Destination $dstExe -Force
    $size = (Get-Item -LiteralPath $dstExe).Length / 1MB
    Write-Host ("完成：{0}（{1:N2} MB）" -f $dstExe, $size) -ForegroundColor Green
    exit 0
}

# ===== -Compress 极限压缩 =====
if ($Compress) {
    if (-not $NoKill) { Stop-StaleProcesses }

    # 打包来源：优先刚发布到桌面的目录；桌面目录已被上次压缩流程清理时，回退套装目录再次出包。
    $srcDir = $PublishDir
    if (-not (Test-Path -LiteralPath $srcDir)) {
        if (Test-Path -LiteralPath $TargetDir) {
            $srcDir = $TargetDir
            Write-Host "  桌面目录不存在，回退套装目录打包：$TargetDir" -ForegroundColor DarkYellow
        }
        else {
            throw "桌面与套装目录均不存在：$PublishDir / $TargetDir，请先执行 -Publish"
        }
    }
    if (-not (Test-Path -LiteralPath $PackDir)) { New-Item -ItemType Directory -Force -Path $PackDir | Out-Null }

    # 0) 双保险：剔除运行时可能再生的图片缓存、字体缓存与调试符号（作用于打包源）
    $cacheDir = Join-Path $srcDir 'config\cache'
    if (Test-Path -LiteralPath $cacheDir) { Remove-Item -LiteralPath $cacheDir -Recurse -Force }
    Remove-FontCache -Root $srcDir
    Remove-PdbArtifacts -Root $srcDir

    # 1) 7z 极限压缩：归档名紧跟 a，排除项显式引号，避免 token 被误解析为归档名；
    #    cache 为图片缓存、fonts 为可再生字体副本、pdb 为调试符号，均不进归档。
    $fontsDir = Join-Path $srcDir 'config\fonts'
    if (Test-Path -LiteralPath $PackFile) { Remove-Item -LiteralPath $PackFile -Force }
    Write-Step "7z 极限压缩 $srcDir -> $PackFile"
    & $SevenZip a -t7z -sccUTF-8 $PackFile "$srcDir" -mx=9 -m0=lzma2 -mfb=273 -ms=on -mmt=on -myx=9 `
        '-xr!cache' '-xr!fonts' '-xr!*.pdb' -y
    if ($LASTEXITCODE -ne 0) { throw "7z 失败，退出码 $LASTEXITCODE" }

    # 2) 镜像转移到目标目录（仅当打包源是桌面目录时；源已是套装目录则只出 7z，不再镜像）。
    #    /MIR 会删除目标上源目录不存在的文件，因此除 settings.json 外，所有用户持久化状态
    #    （队列/进度、扫描目录、歌单、下载记录、视频库、搜索历史、失败置灰记录、日志）与可再生的在线/图片
    #    缓存都必须加入排除清单，否则每次发布会把用户已保存的清单与缓存一并清空。
    if ($srcDir -ne $TargetDir) {
        $stateFiles = @(
            'settings.json', 'playback-state.json', 'local-dirs.json', 'local-songs.json', 'downloads.json',
            'videos.json', 'playlists.json', 'search-history.json', 'failed-tracks.json',
            'lyric-offsets.json', 'player.log', '*.bak*'
        )
        $targetCache = Join-Path $TargetDir 'config\cache'
        $targetImages = Join-Path $TargetDir 'config\images'
        $targetLyrics = Join-Path $TargetDir 'config\lyrics'
        $backupDir = Join-Path $TargetDir 'backup'
        Backup-CurrentExe
        Write-Step "转移 $PublishDir -> $TargetDir（保留用户状态/歌词偏移、歌词与封面归档、音频缓存及备份，不同步字体缓存）"
        # /R:1 /W:1：目标 exe 被占用时只重试 1 次、等待 1 秒即失败，避免默认百万次重试无限挂起。
        & C:\Windows\System32\robocopy.exe "$PublishDir" "$TargetDir" /MIR /XF $stateFiles /XD "$fontsDir" "$targetCache" "$targetImages" "$targetLyrics" "$backupDir" /R:1 /W:1 /NFL /NDL /NJH /NJS | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "robocopy 失败，退出码 $LASTEXITCODE" }
        # /XD 不同步该目录，目标上一轮残留的旧字体缓存需显式清理
        $targetFonts = Join-Path $TargetDir 'config\fonts'
        if (Test-Path -LiteralPath $targetFonts) { Remove-Item -LiteralPath $targetFonts -Recurse -Force }

        # 3) 清理桌面发布文件夹
        Write-Step '清理桌面发布文件夹'
        Remove-Item -LiteralPath $PublishDir -Recurse -Force
    }

    $zipSize = (Get-Item -LiteralPath $PackFile).Length / 1MB
    Write-Host ("`n完成：{0}（{1:N2} MB）+ {2}" -f $PackFile, $zipSize, $TargetDir) -ForegroundColor Green
    exit 0
}
