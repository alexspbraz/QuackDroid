# Builds dist\QuackDroid-<version>-win-x64.zip (portable) and -setup.exe (installer): one exe that needs no .NET installed.
# The installer needs Inno Setup 6 (winget install JRSoftware.InnoSetup).
$ErrorActionPreference = 'Stop'
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is missing' }
$root = $PSScriptRoot
$version = ([xml](Get-Content "$root\src\QuackDroid.csproj")).Project.PropertyGroup.Version | Where-Object { $_ }
# A fresh folder each time: nothing left over from an earlier build can end up in the zip.
$stage = Join-Path ([IO.Path]::GetTempPath()) ("quackdroid-release-" + [Guid]::NewGuid().ToString('N'))
dotnet publish "$root\src\QuackDroid.csproj" -c Release -r win-x64 --self-contained -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $stage
if ($LASTEXITCODE) { throw 'publish failed' }
$log = Join-Path $stage 'selftest.log'
$test = Start-Process "$stage\QuackDroid.exe" -ArgumentList '--selftest', "`"$log`"" -PassThru
# By the log: Windows PowerShell does not always give the exit code of a program started this way.
if (-not $test.WaitForExit(180000) -or (Get-Content $log -Tail 1) -ne 'PASS') { throw "self-test failed, see $log" }
Copy-Item "$root\README.md", "$root\READMORE.md", "$root\LICENSE" $stage
# The exe holds the .NET runtime, whose licence asks for its notices to come along.
# From the package that was packed: the SDK's own folder holds other terms.
$pack = (dotnet msbuild "$root\src\QuackDroid.csproj" -getProperty:NuGetPackageRoot -getProperty:BundledNETCoreAppPackageVersion | ConvertFrom-Json).Properties
$runtime = Join-Path $pack.NuGetPackageRoot "microsoft.netcore.app.runtime.win-x64\$($pack.BundledNETCoreAppPackageVersion)"
Copy-Item "$runtime\LICENSE.TXT" "$stage\dotnet-LICENSE.txt"
Copy-Item "$runtime\THIRD-PARTY-NOTICES.TXT" "$stage\dotnet-ThirdPartyNotices.txt"
New-Item -ItemType Directory -Force "$root\dist" | Out-Null
$zip = "$root\dist\QuackDroid-$version-win-x64.zip"
Compress-Archive -Path "$stage\QuackDroid.exe", "$stage\README.md", "$stage\READMORE.md", "$stage\LICENSE", "$stage\dotnet-LICENSE.txt", "$stage\dotnet-ThirdPartyNotices.txt" -DestinationPath $zip -Force
"$((Get-FileHash $zip).Hash.ToLower())  $(Split-Path $zip -Leaf)`n" | Set-Content "$zip.sha256" -NoNewline
& $iscc /Qp "/DVersion=$version" "/DStage=$stage" "$root\src\installer.iss"
if ($LASTEXITCODE) { throw 'installer failed' }
Remove-Item $stage -Recurse -Force
"$zip  $([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB"
$setup = "$root\dist\QuackDroid-$version-setup.exe"
"$setup  $([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB"
