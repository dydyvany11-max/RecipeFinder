$env:ANDROID_HOME = 'B:\CodexDependencies\RecipeFinder\AndroidSdk'
$env:ANDROID_USER_HOME = 'B:\CodexDependencies\RecipeFinder\android-user'
$env:ANDROID_AVD_HOME = 'B:\CodexDependencies\RecipeFinder\avd'
$env:GRADLE_USER_HOME = 'B:\CodexDependencies\RecipeFinder\gradle'
$env:npm_config_cache = 'B:\CodexDependencies\RecipeFinder\npm-cache'
$jdk = Get-ChildItem 'B:\CodexDependencies\RecipeFinder\jdk17' -Filter javac.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if ($jdk) { $env:JAVA_HOME = Split-Path (Split-Path $jdk.FullName -Parent) -Parent }
$env:Path = "$env:JAVA_HOME\bin;$env:ANDROID_HOME\platform-tools;$env:ANDROID_HOME\emulator;$env:Path"
