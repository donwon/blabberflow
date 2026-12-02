param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'build'))
$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
if (!$msbuild) { throw 'Install Visual Studio 2022 Build Tools and the .NET Framework 4.8 targeting pack.' }
$csc = Join-Path $msbuild 'MSBuild\Current\Bin\Roslyn\csc.exe'
$refs = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$assemblies = 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Speech','UIAutomationClient','UIAutomationTypes','WindowsBase','Accessibility'
$references = @($assemblies | ForEach-Object { "/reference:$(Join-Path $refs ($_.ToString() + '.dll'))" })
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$out = Join-Path (Resolve-Path $OutputDirectory).Path 'Blabberflow.exe'
& $csc /nologo /noconfig /nostdlib+ /warn:4 /optimize+ /target:winexe /platform:AnyCPU /langversion:latest "/win32manifest:$(Join-Path $PSScriptRoot 'app.manifest')" "/out:$out" $references (Join-Path $PSScriptRoot 'Blabberflow.cs')
if ($LASTEXITCODE -ne 0) { throw "C# build failed: $LASTEXITCODE" }
Write-Output $out
