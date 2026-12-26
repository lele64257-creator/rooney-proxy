$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$out = "dist/RooneyProxy"
New-Item -Force -ItemType Directory $out | Out-Null
$version = "1.0.2903.40"
$package = "dist/webview.zip"
Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg" -OutFile $package
Expand-Archive $package dist/sdk -Force
Copy-Item dist/sdk/lib/net462/Microsoft.Web.WebView2.Core.dll,dist/sdk/lib/net462/Microsoft.Web.WebView2.WinForms.dll,dist/sdk/runtimes/win-x64/native/WebView2Loader.dll,dist/sdk/LICENSE.txt,dist/sdk/NOTICE.txt $out -Force
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /resource:index.html,index.html "/out:$out/RooneyProxy.exe" "/reference:System.dll,System.Core.dll,System.Windows.Forms.dll,System.Drawing.dll,$out/Microsoft.Web.WebView2.Core.dll,$out/Microsoft.Web.WebView2.WinForms.dll" Proxy.cs
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Compress-Archive $out dist/RooneyProxy-Windows-x64.zip -Force
