# Builds the release files in dist\:
#   Underline-<version>-win64.zip        portable package (extract and run)
#   Underline-Setup-<version>.exe        installer (per-user, no admin rights; includes uninstall.exe)
# Settings, cache and logs are never included.
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
& "$dir\build.ps1"
if (-not (Test-Path "$dir\Underline.exe")) { throw "Build failed." }
foreach ($g in "translation\runtime\onnxruntime.dll", "translation\opus\entr\decoder.onnx", "LICENSE", "THIRD-PARTY-NOTICES.txt", "README.md", "installer\Setup.cs") {
    if (-not (Test-Path "$dir\$g")) { throw "Missing: $g" }
}
$v = (Get-Item "$dir\Underline.exe").VersionInfo; $version = "$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart)"
$dist = "$dir\dist"; $stage = "$dist\Underline"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force "$stage\translation" | Out-Null
Copy-Item "$dir\Underline.exe", "$dir\LICENSE", "$dir\THIRD-PARTY-NOTICES.txt", "$dir\README.md" $stage
# Translation engine: OPUS-MT (ONNX) + ONNX Runtime. The old engine (translateLocally + Firefox models) is disabled
# in the code for now and is not packaged.
Copy-Item "$dir\translation\runtime" "$stage\translation\runtime" -Recurse
Copy-Item "$dir\translation\opus" "$stage\translation\opus" -Recurse

# Zip with forward-slash entry names (Compress-Archive in PowerShell 5.1 uses backslashes, which some unzip tools mishandle)
Add-Type -AssemblyName System.IO.Compression.FileSystem
function New-Zip($from, $zip) {
    if (Test-Path $zip) { Remove-Item $zip -Force }
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($f in Get-ChildItem $from -Recurse -File) {
            $name = 'Underline/' + $f.FullName.Substring($from.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $name, 'Optimal')
        }
    } finally { $archive.Dispose() }
}
$zip = "$dist\Underline-$version-win64.zip"
New-Zip $stage $zip

# Installer: uninstall.exe (no payload) goes into the payload; Setup.exe embeds the payload
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$ver = "$dist\BuildInfo.cs"
[IO.File]::WriteAllText($ver, @"
[assembly: System.Reflection.AssemblyVersion("$version.0")]
[assembly: System.Reflection.AssemblyFileVersion("$version.0")]
static class BuildInfo { public const string Version = "$version"; }
"@)
$refs = '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.IO.Compression.dll', '/r:Microsoft.CSharp.dll', '/r:System.Core.dll'
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ "/out:$stage\uninstall.exe" $refs "/win32icon:$dir\underline.ico" `
    "/res:$dir\underline.ico,underline.ico" "$dir\installer\Setup.cs" $ver
if ($LASTEXITCODE -ne 0) { throw "uninstall.exe build failed." }
$payload = "$dist\payload.zip"
New-Zip $stage $payload
$setup = "$dist\Underline-Setup-$version.exe"
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ "/out:$setup" $refs "/win32icon:$dir\underline.ico" `
    "/res:$payload,payload.zip" "/res:$dir\underline.ico,underline.ico" "$dir\installer\Setup.cs" $ver
if ($LASTEXITCODE -ne 0) { throw "Setup build failed." }
Remove-Item $payload, $ver -Force
Remove-Item $stage -Recurse -Force
"Ready: $zip  ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"
"Ready: $setup  ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB)"
