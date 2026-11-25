<#
Installs the REBOCAP C# SDK v2 into Assets/ThirdParty/Rebocap.
The SDK archive has no license file, so the repository does not redistribute it; the installed files are ignored by Git.
Every file is checked against the SHA-256 of the version the application was verified with.

  ./Tools/Install-RebocapSdk.ps1                  download the official archive and install
  ./Tools/Install-RebocapSdk.ps1 -Archive <zip>   install from an archive downloaded by hand
  ./Tools/Install-RebocapSdk.ps1 -Check           only verify the installed files
#>
param(
    [string]$Archive = '',
    [switch]$Check
)
$ErrorActionPreference = 'Stop'
$taskProject = Split-Path -Parent $PSScriptRoot
$taskTarget = Join-Path $taskProject 'Assets\ThirdParty\Rebocap'
$taskUrl = 'https://doc.rebocap.com/ja/img/files/csharp_sdk_with_demo_v2.zip'
$taskArchiveHash = 'F0677E2406DBCE0EDB095FE21C87B26032DE76FCD6A4430F96FC6D38ABB4D4BF'
$taskSourceHash = '7460B1503D3E39B4394438572A64B38D7079BB2A1FF83A26F5C9235FE89AD20D'
$taskDllHash = '0EDAFCE6C520BB4EB2832CDAE7B47A23723DA0972492FA97322E7D53D2533996'
$taskSourcePath = Join-Path $taskTarget 'RebocapWsSdk.cs'
$taskPluginPath = Join-Path $taskTarget 'Plugins'
$taskDllPath = Join-Path $taskPluginPath 'x86_64\rebocap_ws_sdk.dll'

function Assert-Installed {
    foreach ($taskFile in @{ $taskSourcePath = $taskSourceHash; $taskDllPath = $taskDllHash }.GetEnumerator()) {
        if (-not (Test-Path -LiteralPath $taskFile.Key)) { throw "REBOCAP SDK is not installed ($($taskFile.Key) is missing). Run Tools/Install-RebocapSdk.ps1." }
        $taskActual = (Get-FileHash -LiteralPath $taskFile.Key -Algorithm SHA256).Hash
        if ($taskActual -ne $taskFile.Value) { throw "$($taskFile.Key) differs from the verified SDK. Run Tools/Install-RebocapSdk.ps1 again." }
    }
    # The meta files fix the GUIDs and restrict the native DLL to Windows x64.
    foreach ($taskAsset in @($taskSourcePath, $taskPluginPath, (Split-Path -Parent $taskDllPath), $taskDllPath)) {
        if (-not (Test-Path -LiteralPath ($taskAsset + '.meta'))) { throw "$taskAsset.meta is missing. Run Tools/Install-RebocapSdk.ps1 again." }
    }
}

if ($Check) {
    Assert-Installed
    Write-Output 'REBOCAP SDK is installed and matches the verified version.'
    return
}

if (-not $Archive) {
    $Archive = Join-Path $taskProject 'Logs\sdk-download\csharp_sdk_with_demo_v2.zip'
    if (-not (Test-Path -LiteralPath $Archive)) {
        New-Item -ItemType Directory -Path (Split-Path -Parent $Archive) -Force | Out-Null
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $taskUrl -OutFile $Archive -UseBasicParsing
    }
}
$taskArchiveActual = (Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash
if ($taskArchiveActual -ne $taskArchiveHash) {
    throw "Archive SHA-256 $taskArchiveActual differs from the verified SDK $taskArchiveHash. A changed SDK must be re-verified on the device before use."
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$taskEntries = @{}
$taskZip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
try {
    foreach ($taskName in @('RebocapWsSdk.cs', 'rebocap_ws_sdk.dll')) {
        $taskEntry = $taskZip.GetEntry($taskName)
        if ($null -eq $taskEntry) { throw "$taskName is not in $Archive." }
        $taskBuffer = New-Object IO.MemoryStream
        $taskStream = $taskEntry.Open()
        try { $taskStream.CopyTo($taskBuffer) } finally { $taskStream.Dispose() }
        $taskEntries[$taskName] = $taskBuffer.ToArray()
    }
} finally { $taskZip.Dispose() }

# Integration patch: IDisposable releases the native handle before a Unity domain reload,
# and the finalizer and Close skip a handle that was already released.
$n = "`r`n"
$taskText = [Text.Encoding]::UTF8.GetString($taskEntries['RebocapWsSdk.cs'])
$taskEdits = @(
    @(('    public class RebocapWsSdk' + $n), ('    public class RebocapWsSdk : IDisposable' + $n)),
    @(('            rebocap_ws_sdk_release(_handle);' + $n + '        }' + $n),
      ('            if (_handle != IntPtr.Zero) rebocap_ws_sdk_release(_handle);' + $n + '        }' + $n + $n +
       '        // Integration patch: release native ownership deterministically before Unity domain reload.' + $n +
       '        public void Dispose()' + $n + '        {' + $n +
       '            if (_handle == IntPtr.Zero) return;' + $n +
       '            Close();' + $n +
       '            rebocap_ws_sdk_release(_handle);' + $n +
       '            _handle = IntPtr.Zero;' + $n +
       '            GC.SuppressFinalize(this);' + $n +
       '        }' + $n)),
    @('            rebocap_ws_sdk_close(_handle);', '            if (_handle != IntPtr.Zero) rebocap_ws_sdk_close(_handle);'),
    @('private readonly IntPtr _handle;', 'private IntPtr _handle;'),
    # Integration patch: the native rebocap_ws_sdk_new takes a second argument (0 = rotations relative to the parent,
    # 1 = global rotations) that the v2 wrapper does not pass, which leaves the choice to whatever the register holds.
    # Checked against the running client on 2026-11-25: 0 gives identity in the unmapped toe and finger joints,
    # 1 repeats the parent's rotation there, and the unpatched call behaved like 1.
    @('            _handle = rebocap_ws_sdk_new((int)coordinateSpaceType);',
      '            _handle = rebocap_ws_sdk_new((int)coordinateSpaceType, globalRotations ? 1 : 0);'),
    @('        public RebocapWsSdk(CoordinateSpaceType coordinateSpaceType=CoordinateSpaceType.UnityCoordinate)',
      '        public RebocapWsSdk(CoordinateSpaceType coordinateSpaceType=CoordinateSpaceType.UnityCoordinate, bool globalRotations=false)'),
    @('        private static extern IntPtr rebocap_ws_sdk_new(int coordinateType);',
      '        private static extern IntPtr rebocap_ws_sdk_new(int coordinateType, int useGlobalRotation);')
)
foreach ($taskEdit in $taskEdits) {
    $taskCount = [regex]::Matches($taskText, [regex]::Escape($taskEdit[0])).Count
    if ($taskCount -ne 1) { throw "SDK patch anchor occurs $taskCount times instead of once: $($taskEdit[0].Trim())" }
    $taskText = $taskText.Replace($taskEdit[0], $taskEdit[1])
}
$taskText += $n

New-Item -ItemType Directory -Path (Split-Path -Parent $taskDllPath) -Force | Out-Null
[IO.File]::WriteAllText($taskSourcePath, $taskText, (New-Object Text.UTF8Encoding $false))
[IO.File]::WriteAllBytes($taskDllPath, $taskEntries['rebocap_ws_sdk.dll'])

$taskFolderImporter = "folderAsset: yes`nDefaultImporter:`n  externalObjects: {}`n  userData: `n  assetBundleName: `n  assetBundleVariant: `n"
$taskPluginImporter = @'
PluginImporter:
  externalObjects: {}
  serializedVersion: 2
  iconMap: {}
  executionOrder: {}
  defineConstraints: []
  isPreloaded: 0
  isOverridable: 0
  isExplicitlyReferenced: 0
  validateReferences: 1
  platformData:
  - first:
      Any:
    second:
      enabled: 0
      settings: {}
  - first:
      Editor: Editor
    second:
      enabled: 1
      settings:
        CPU: x86_64
        OS: Windows
  - first:
      Standalone: Win64
    second:
      enabled: 1
      settings:
        CPU: x86_64
  userData:
  assetBundleName:
  assetBundleVariant:
'@
foreach ($taskMeta in @(
    @($taskSourcePath, '669e956488af81a44b3d29dea7605f11', ''),
    @($taskPluginPath, '7f1e66c376c56b74da5863ce12f778d0', $taskFolderImporter),
    @((Split-Path -Parent $taskDllPath), '69996e458a68dec4a93ce77c6565f434', $taskFolderImporter),
    @($taskDllPath, '9514968e183a4279a2b0f9691a0784db', (($taskPluginImporter -replace "`r`n", "`n") + "`n"))
)) {
    [IO.File]::WriteAllText($taskMeta[0] + '.meta', "fileFormatVersion: 2`nguid: $($taskMeta[1])`n$($taskMeta[2])")
}

Assert-Installed
Write-Output "Installed REBOCAP C# SDK v2 into $taskTarget (ignored by Git)."
