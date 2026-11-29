# Builds Underline.exe with the C# compiler that ships with Windows. Closes the app first if it is running.
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
Get-Process Underline -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wm = "C:\Windows\System32\WinMetadata"
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /unsafe /platform:x64 `
    "/out:$dir\Underline.exe" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll `
    "/r:$wm\Windows.Media.winmd" "/r:$wm\Windows.Foundation.winmd" "/r:$wm\Windows.Graphics.winmd" "/r:$wm\Windows.Storage.winmd" "/r:$wm\Windows.Globalization.winmd" "/r:$fw\System.Runtime.dll" "/r:$fw\System.Runtime.WindowsRuntime.dll" `
    $(if (Test-Path "$dir\underline.ico") { "/win32icon:$dir\underline.ico" }) `
    "$dir\Underline.cs" "$dir\Opus.cs"
