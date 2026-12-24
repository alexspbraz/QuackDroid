# Builds a .dex next to each .java here. Needs the Android SDK and a JDK (Android Studio has one).
$sdk = "$env:LOCALAPPDATA\Android\Sdk"
$jdk = "$env:ProgramFiles\Android\Android Studio\jbr"
$env:JAVA_HOME = $jdk
$jar = (Get-ChildItem "$sdk\platforms\*\android.jar" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
$d8 = (Get-ChildItem "$sdk\build-tools\*\d8.bat" | Sort-Object FullName | Select-Object -Last 1).FullName
foreach ($source in Get-ChildItem "$PSScriptRoot\*.java") {
    $out = Join-Path ([IO.Path]::GetTempPath()) "$($source.BaseName)-$PID"
    New-Item -ItemType Directory -Force $out | Out-Null
    & "$jdk\bin\javac.exe" --release 8 -classpath $jar -d $out $source.FullName
    if ($LASTEXITCODE) { exit 1 }
    & $d8 --release --min-api 21 --lib $jar --output $out (Get-ChildItem "$out\*.class").FullName
    if ($LASTEXITCODE) { exit 1 }
    Copy-Item "$out\classes.dex" "$PSScriptRoot\$($source.BaseName).dex"
    Remove-Item -Recurse -Force $out
}
