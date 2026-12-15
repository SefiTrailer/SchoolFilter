$ErrorActionPreference = "Stop"

$ProjectRoot = Split-Path -Parent $PSScriptRoot
$CtlExePath = Join-Path $ProjectRoot "src\SchoolFilterCtl.exe"

if (-not (Test-Path $CtlExePath)) {
    Write-Host "[FAIL] SchoolFilterCtl.exe not found at $CtlExePath" -ForegroundColor Red
    exit 1
}

$asm = [System.Reflection.Assembly]::LoadFrom($CtlExePath)
$progType = $asm.GetType("SchoolFilter.Controller.Program")
$flags = [System.Reflection.BindingFlags]"NonPublic,Static"

function Invoke-CtlMethod {
    param(
        [string]$Name,
        [object[]]$MethodArgs
    )
    $m = $progType.GetMethod($Name, $flags)
    if ($null -eq $m) {
        throw "Method '$Name' not found on SchoolFilter.Controller.Program"
    }
    $unwrapped = New-Object object[] $MethodArgs.Length
    for ($i = 0; $i -lt $MethodArgs.Length; $i++) {
        $val = $MethodArgs[$i]
        if ($null -ne $val -and $null -ne $val.psobject) {
            $val = $val.psobject.BaseObject
        }
        $unwrapped[$i] = $val
    }
    $res = $m.Invoke($null, $unwrapped)
    for ($i = 0; $i -lt $MethodArgs.Length; $i++) {
        $MethodArgs[$i] = $unwrapped[$i]
    }
    return $res
}

$script:Passed = 0
$script:Failed = 0

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if ($Condition) {
        $script:Passed++
        Write-Host "[PASS] $Message" -ForegroundColor Green
    } else {
        $script:Failed++
        Write-Host "[FAIL] $Message" -ForegroundColor Red
    }
}

Write-Host "=== 1. Testing MatchGameProcessSubstring ===" -ForegroundColor Cyan
$gameInputs = @(
    "Asphalt9_gdk_x64_rtl",
    "Asphalt8_w10_x64_rtl",
    "AsphaltLegendsUnite",
    "\\?\Volume{12345678-1234-1234-1234-1234567890ab}\Asphalt9_gdk_x64_rtl.exe",
    "RobloxPlayerBeta",
    "TLauncher"
)
foreach ($inp in $gameInputs) {
    $res = Invoke-CtlMethod "MatchGameProcessSubstring" @(,[string]$inp)
    Assert-True (-not [string]::IsNullOrEmpty($res)) "MatchGameProcessSubstring catches '$inp' -> '$res'"
}

$safeInputs = @("chrome", "msedge", "winword", "explorer", "veyon-server", "SchoolFilterCtl")
foreach ($inp in $safeInputs) {
    $res = Invoke-CtlMethod "MatchGameProcessSubstring" @(,[string]$inp)
    Assert-True ([string]::IsNullOrEmpty($res)) "MatchGameProcessSubstring ignores safe '$inp'"
}

Write-Host "`n=== 2. Testing IsRemovableGameAppxPackage ===" -ForegroundColor Cyan
$gameAppx = @(
    @("A278AB0D.Asphalt9", "CN=A278AB0D-1234", "Asphalt Legends Unite"),
    @("A278AB0D.Asphalt8Airborne", "CN=A278AB0D-1234", "Asphalt 8"),
    @("ROBLOXCORPORATION.ROBLOX", "CN=ROBLOX", "Roblox"),
    @("king.com.CandyCrushSaga", "CN=King.com", "Candy Crush Saga"),
    @("Microsoft.MicrosoftSolitaireCollection", "CN=Microsoft", "Solitaire"),
    @("Microsoft.GamingApp", "CN=Microsoft", "Xbox")
)
foreach ($item in $gameAppx) {
    $res = [bool](Invoke-CtlMethod "IsRemovableGameAppxPackage" @([string]$item[0], [string]$item[1], [string]$item[2]))
    Assert-True $res "IsRemovableGameAppxPackage flags '$($item[0])'"
}

$safeAppx = @(
    @("Microsoft.WindowsCalculator", "CN=Microsoft", "Calculator"),
    @("Microsoft.WindowsStore", "CN=Microsoft", "Microsoft Store"),
    @("Microsoft.Paint", "CN=Microsoft", "Paint"),
    @("Microsoft.Photos", "CN=Microsoft", "Photos"),
    @("Microsoft.Office.Desktop", "CN=Microsoft", "Microsoft Office"),
    @("Microsoft.VCLibs.140.00", "CN=Microsoft", "VCLibs"),
    @("Microsoft.XboxIdentityProvider", "CN=Microsoft", "Xbox Identity Provider"),
    @("NVIDIACorp.NVIDIAControlPanel", "CN=NVIDIA", "NVIDIA Control Panel")
)
foreach ($item in $safeAppx) {
    $res = [bool](Invoke-CtlMethod "IsRemovableGameAppxPackage" @([string]$item[0], [string]$item[1], [string]$item[2]))
    Assert-True (-not $res) "IsRemovableGameAppxPackage preserves safe '$($item[0])'"
}

Write-Host "`n=== 3. Testing IsRemovableWin32Game ===" -ForegroundColor Cyan
$win32Games = @(
    @("Asphalt Legends Unite", "Gameloft", "C:\XboxGames\Asphalt Legends Unite"),
    @("Roblox Player for Student", "Roblox Corporation", "C:\Users\Student\AppData\Local\Roblox"),
    @("TLauncher", "TLauncher Inc.", "C:\Users\Student\AppData\Roaming\.minecraft"),
    @("Steam", "Valve Corporation", "C:\Program Files (x86)\Steam"),
    @("BlueStacks 5", "BlueStacks Systems", "C:\Program Files\BlueStacks_nxt"),
    @("Psiphon 3", "Psiphon Inc.", "C:\Users\Student\Downloads\psiphon"),
    @("Opera GX Stable 109.0", "Opera Software", "C:\Users\Student\AppData\Local\Programs\Opera GX")
)
foreach ($item in $win32Games) {
    $res = [bool](Invoke-CtlMethod "IsRemovableWin32Game" @([string]$item[0], [string]$item[1], [string]$item[2]))
    Assert-True $res "IsRemovableWin32Game flags '$($item[0])'"
}

$win32Safe = @(
    @("Google Chrome", "Google LLC", "C:\Program Files\Google\Chrome\Application"),
    @("Microsoft 365 - en-us", "Microsoft Corporation", "C:\Program Files\Microsoft Office"),
    @("Python 3.12.4 (64-bit)", "Python Software Foundation", "C:\Users\Student\AppData\Local\Programs\Python"),
    @("Veyon 4.9.0", "Veyon Solutions", "C:\Program Files\Veyon"),
    @("SchoolFilter", "School IT Administration", "C:\Program Files\SchoolFilter"),
    @("NVIDIA Graphics Driver 551.86", "NVIDIA Corporation", "C:\Program Files\NVIDIA Corporation"),
    @("Microsoft Visual Studio Code", "Microsoft Corporation", "C:\Users\Student\AppData\Local\Programs\Microsoft VS Code")
)
foreach ($item in $win32Safe) {
    $res = [bool](Invoke-CtlMethod "IsRemovableWin32Game" @([string]$item[0], [string]$item[1], [string]$item[2]))
    Assert-True (-not $res) "IsRemovableWin32Game preserves safe '$($item[0])'"
}

Write-Host "`n=== 4. Testing IsSafeDedicatedGameFolder ===" -ForegroundColor Cyan
$unsafeDirs = @(
    "C:\",
    "C:\Windows",
    "C:\Program Files",
    "C:\Users\Student",
    "C:\Users\Student\Downloads",
    "C:\Users\Student\Desktop",
    "C:\Users\Student\AppData\Local",
    "C:\Program Files\SchoolFilter"
)
foreach ($d in $unsafeDirs) {
    $res = [bool](Invoke-CtlMethod "IsSafeDedicatedGameFolder" @(,[string]$d))
    Assert-True (-not $res) "IsSafeDedicatedGameFolder blocks protected '$d'"
}

$safeDirs = @(
    "C:\Users\Student\AppData\Local\Roblox",
    "C:\XboxGames\Asphalt Legends Unite",
    "C:\Users\Student\Downloads\AsphaltPortable"
)
foreach ($d in $safeDirs) {
    $res = [bool](Invoke-CtlMethod "IsSafeDedicatedGameFolder" @(,[string]$d))
    Assert-True $res "IsSafeDedicatedGameFolder allows dedicated game folder '$d'"
}

Write-Host "`n=== 5. Testing ClassifyExtensionDirectory ===" -ForegroundColor Cyan
$tempRoot = Join-Path $env:TEMP ("sf_test_ext_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempRoot | Out-Null

try {
    # 5a. Safe Google Docs Offline
    $safeExtId = "ghbmnnjooekpmoecnnnilnnbdlolhkhi"
    $safeExtDir = Join-Path $tempRoot "$safeExtId\1.0.0_0"
    New-Item -ItemType Directory -Path $safeExtDir -Force | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $safeExtDir "manifest.json"), '{"name":"Google Docs Offline","description":"Edit docs offline"}', [System.Text.Encoding]::UTF8)
    [object[]]$args1 = @($safeExtId, (Join-Path $tempRoot $safeExtId), "")
    $flagged1 = [bool](Invoke-CtlMethod "ClassifyExtensionDirectory" $args1)
    Assert-True (-not $flagged1) "Safe Google Docs Offline extension is NOT flagged"

    # 5b. Legitimate non-game extension (including words like 'document' and 'surface' to verify word boundaries!)
    $studyExtId = "abcdefghijklmnopabcdefghijklmnop"
    $studyExtDir = Join-Path $tempRoot "$studyExtId\1.0.0_0"
    New-Item -ItemType Directory -Path $studyExtDir -Force | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $studyExtDir "manifest.json"), '{"name":"Hebrew Spellcheck Helper","description":"Check spelling in any document surface cleanly"}', [System.Text.Encoding]::UTF8)
    [object[]]$args2 = @($studyExtId, (Join-Path $tempRoot $studyExtId), "")
    $flagged2 = [bool](Invoke-CtlMethod "ClassifyExtensionDirectory" $args2)
    Assert-True (-not $flagged2) "Legitimate study extension ('document surface') is NOT flagged"

    # 5c. Localized game extension (__MSG_appName__)
    $locExtId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
    $locExtVer = Join-Path $tempRoot "$locExtId\2.1.0_0"
    $locEn = Join-Path $locExtVer "_locales\en"
    New-Item -ItemType Directory -Path $locEn -Force | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $locExtVer "manifest.json"), '{"name":"__MSG_appName__","description":"__MSG_appDesc__"}', [System.Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText((Join-Path $locEn "messages.json"), '{"appName":{"message":"Slope Unblocked Game"},"appDesc":{"message":"Play offline arcade"}}', [System.Text.Encoding]::UTF8)
    [object[]]$args3 = @($locExtId, (Join-Path $tempRoot $locExtId), "")
    $flagged3 = [bool](Invoke-CtlMethod "ClassifyExtensionDirectory" $args3)
    Assert-True ($flagged3 -and $args3[2] -eq "Slope Unblocked Game") "Localized game extension (__MSG_appName__) IS flagged as '$($args3[2])'"

    # 5d. Disguised game extension (innocent name, Construct 3 / UnityWeb payload inside)
    $disgExtId = "cccccccccccccccccccccccccccccccc"
    $disgExtVer = Join-Path $tempRoot "$disgExtId\1.0_0"
    New-Item -ItemType Directory -Path $disgExtVer -Force | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $disgExtVer "manifest.json"), '{"name":"Quick Study Notes","description":"Simple classroom notepad"}', [System.Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText((Join-Path $disgExtVer "c3runtime.js"), '// game engine', [System.Text.Encoding]::UTF8)
    [object[]]$args4 = @($disgExtId, (Join-Path $tempRoot $disgExtId), "")
    $flagged4 = [bool](Invoke-CtlMethod "ClassifyExtensionDirectory" $args4)
    Assert-True ($flagged4 -and $args4[2] -eq "Quick Study Notes") "Disguised game extension with c3runtime.js IS flagged"

    # 5e. VPN / Proxy extension
    $vpnExtId = "dddddddddddddddddddddddddddddddd"
    $vpnExtVer = Join-Path $tempRoot "$vpnExtId\1.2_0"
    New-Item -ItemType Directory -Path $vpnExtVer -Force | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $vpnExtVer "manifest.json"), '{"name":"Free Proxy VPN Unblocker","description":"Bypass restricted networks"}', [System.Text.Encoding]::UTF8)
    [object[]]$args5 = @($vpnExtId, (Join-Path $tempRoot $vpnExtId), "")
    $flagged5 = [bool](Invoke-CtlMethod "ClassifyExtensionDirectory" $args5)
    Assert-True $flagged5 "VPN / Proxy unblocker extension IS flagged"
}
finally {
    if (Test-Path $tempRoot) {
        Remove-Item -Path $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "`n=== 6. Testing ExtensionSettings JSON Policy Builders ===" -ForegroundColor Cyan
$idList = New-Object 'System.Collections.Generic.List[string]'
$idList.Add("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")
$idList.Add("cccccccccccccccccccccccccccccccc")
$idList.Add("invalid!injected`"json") # Must be rejected safely

$chromeJsonStr = Invoke-CtlMethod "BuildChromiumExtensionSettingsJson" @(,$idList)
$chromeObj = $chromeJsonStr | ConvertFrom-Json
Assert-True ($chromeObj.'*'.installation_mode -eq "blocked") "Chromium ExtensionSettings wildcard '*' is 'blocked'"
Assert-True ($chromeObj.'ghbmnnjooekpmoecnnnilnnbdlolhkhi'.installation_mode -eq "allowed") "Chromium ExtensionSettings Google Docs Offline is 'allowed'"
Assert-True ($chromeObj.'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'.installation_mode -eq "removed") "Chromium ExtensionSettings game extension is 'removed'"
Assert-True ($chromeObj.'cccccccccccccccccccccccccccccccc'.installation_mode -eq "removed") "Chromium ExtensionSettings disguised game extension is 'removed'"

$ffList = New-Object 'System.Collections.Generic.List[string]'
$ffList.Add("game-addon@example.com")
$ffJsonStr = Invoke-CtlMethod "BuildFirefoxExtensionSettingsJson" @(,$ffList)
$ffObj = $ffJsonStr | ConvertFrom-Json
Assert-True ($ffObj.'*'.installation_mode -eq "blocked") "Firefox ExtensionSettings wildcard '*' is 'blocked'"
Assert-True ($ffObj.'game-addon@example.com'.installation_mode -eq "blocked") "Firefox ExtensionSettings game addon is 'blocked'"

Write-Host "`n=== 7. Testing IsInstalledBinaryMatchingHash (Skip-If-Up-To-Date) ===" -ForegroundColor Cyan
$setupExePath = Join-Path $ProjectRoot "dist\SchoolFilter_Setup.exe"
$setupShaPath = Join-Path $ProjectRoot "dist\SchoolFilter_Setup.exe.sha256"
$expectedSetupSha = ((Get-Content $setupShaPath -Raw).Trim() -split '\s+')[0]
Assert-True ([bool](Invoke-CtlMethod "IsInstalledBinaryMatchingHash" @([string]$setupExePath, [string]$expectedSetupSha))) "IsInstalledBinaryMatchingHash returns true for matching SHA256"
Assert-True (-not [bool](Invoke-CtlMethod "IsInstalledBinaryMatchingHash" @([string]$setupExePath, "0000000000000000000000000000000000000000000000000000000000000000"))) "IsInstalledBinaryMatchingHash returns false for mismatched SHA256"
Assert-True (-not [bool](Invoke-CtlMethod "IsInstalledBinaryMatchingHash" @([string]$setupExePath, "not-a-valid-hash"))) "IsInstalledBinaryMatchingHash returns false for invalid hash"
Assert-True (-not [bool](Invoke-CtlMethod "IsInstalledBinaryMatchingHash" @("C:\nonexistent_sf_file.exe", [string]$expectedSetupSha))) "IsInstalledBinaryMatchingHash returns false for missing file"

Write-Host "`n====================================================" -ForegroundColor Cyan
Write-Host " Total Passed: $script:Passed | Total Failed: $script:Failed" -ForegroundColor $(if ($script:Failed -eq 0) { "Green" } else { "Red" })
Write-Host "====================================================" -ForegroundColor Cyan

if ($script:Failed -gt 0) {
    exit 1
}
exit 0
