[CmdletBinding()]
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\6000.0.85f2\Editor\Unity.exe',
    [string]$Template = "$env:USERPROFILE\Documents\vunity\ValheimTemplate",
    [string]$Reference = "$env:USERPROFILE\Documents\vunity\Valheim-1.0.32-b27032906"
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Project'
$log = Join-Path $project 'Build.log'
if (!(Test-Path -LiteralPath $Editor -PathType Leaf)) { throw "Unity editor not found: $Editor" }
$textures = (Resolve-Path -LiteralPath (Join-Path $Reference 'Assets\Texture2D')).Path
foreach ($name in 'DustMoteParticle.png', 'bubble01.png') {
    $source = Join-Path $textures $name
    if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing particle source: $source" }
    Get-FileHash -LiteralPath $source
}
if (!(Test-Path -LiteralPath $project)) {
    New-Item -ItemType Directory -Path $project | Out-Null
    foreach ($folder in 'Assets', 'Packages', 'ProjectSettings') {
        Copy-Item -LiteralPath (Join-Path $Template $folder) -Destination $project -Recurse
    }
}
$lockFile = Join-Path $project 'Temp\UnityLockfile'
if (Test-Path -LiteralPath $lockFile) {
    # Failed batch builds can leave an unlocked file. Let Unity handle that file itself.
    try { [IO.File]::Open($lockFile, 'Open', 'Read', 'None').Dispose() }
    catch { throw "The Unity project is locked: $project" }
}
$assets = Join-Path $project 'Assets\DiveIn'
New-Item -ItemType Directory -Force -Path "$assets\Editor" | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot\BuildUnderwater.cs" -Destination "$assets\Editor"
Copy-Item -LiteralPath "$PSScriptRoot\Underwater.shader" -Destination $assets
$arguments = "-batchmode -nographics -quit -projectPath `"$project`" -executeMethod BuildUnderwater.Run -diveInTextures `"$textures`" -logFile `"$log`""
$unity = Start-Process -FilePath $Editor -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
if ($unity.ExitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'DiveIn bundle ready')) {
    throw "Bundle build failed. See $log"
}
Copy-Item -LiteralPath "$project\Bundles\divein_underwater" -Destination "$PSScriptRoot\divein_underwater"
Get-FileHash -LiteralPath "$PSScriptRoot\divein_underwater"
