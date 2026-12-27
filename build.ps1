$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$out = "dist/RooneyProxy"
New-Item -Force -ItemType Directory $out | Out-Null
$version = "1.0.2903.40"
$package = "dist/webview.zip"
Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg" -OutFile $package
Expand-Archive $package dist/sdk -Force
Copy-Item dist/sdk/lib/net462/Microsoft.Web.WebView2.Core.dll,dist/sdk/lib/net462/Microsoft.Web.WebView2.WinForms.dll,dist/sdk/runtimes/win-x64/native/WebView2Loader.dll,dist/sdk/LICENSE.txt,dist/sdk/NOTICE.txt $out -Force
Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/yamldotnet/16.3.0/yamldotnet.16.3.0.nupkg" -OutFile dist/yaml.zip
if ((Get-FileHash dist/yaml.zip).Hash -ne "e068bcc1243c46c8bfdfe2f27a026bfff03cde7c67d9f37c2cdd70bd24a9dfd4") { throw "YamlDotNet checksum mismatch" }
Expand-Archive dist/yaml.zip dist/yaml -Force
Copy-Item dist/yaml/lib/net47/YamlDotNet.dll,YamlDotNet-LICENSE.txt $out -Force
$csc = "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
$libs = "System.dll,System.Core.dll,System.Security.dll,System.IO.Compression.dll,System.Web.Extensions.dll,System.Windows.Forms.dll,System.Drawing.dll"
& $csc /nologo /target:winexe /win32icon:Rooney.ico /platform:x64 /optimize+ /resource:index.html,index.html "/out:$out/RooneyProxy.exe" "/reference:$libs,$out/YamlDotNet.dll,$out/Microsoft.Web.WebView2.Core.dll,$out/Microsoft.Web.WebView2.WinForms.dll" Proxy.cs Engine.cs Account.cs Updates.cs
if ($LASTEXITCODE -ne 0) { throw "Client build failed" }
$resources = @("RooneyProxy.exe","Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll","WebView2Loader.dll","LICENSE.txt","NOTICE.txt","YamlDotNet.dll","YamlDotNet-LICENSE.txt") | ForEach-Object { "/resource:$out/$_,$_" }
& $csc /nologo /target:winexe /win32icon:Rooney.ico /platform:x64 /optimize+ /out:dist/RooneyProxy-Setup-3.10.0.exe "/reference:$libs,Microsoft.CSharp.dll" @resources Setup.cs
if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }
