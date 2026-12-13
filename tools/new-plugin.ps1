param(
    [Parameter(Mandatory = $true)][string]$Name,
    [string]$OutputPath,
    [string]$Author = '',
    [string]$Description = ''
)

# Generates a minimal ValleyRain plugin project.
# Usage:
#   .\tools\new-plugin.ps1 -Name MyPlugin
#   .\tools\new-plugin.ps1 -Name MyPlugin -OutputPath samples\MyPlugin -Author Me
$ErrorActionPreference = 'Stop'

if ($Name -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') {
    throw "Plugin name must be a valid C# identifier: $Name"
}

$root = Split-Path -Parent $PSScriptRoot
if (-not $OutputPath) { $OutputPath = Join-Path $root ('samples\' + $Name) }
$OutputPath = [System.IO.Path]::GetFullPath($OutputPath)
if (Test-Path $OutputPath) {
    throw "Output path already exists: $OutputPath"
}

$hostProject = Join-Path $root 'src\ValleyRain\ValleyRain.csproj'
$baseUri = New-Object System.Uri(($OutputPath.TrimEnd('\') + '\'))
$hostUri = New-Object System.Uri($hostProject)
$relativeHost = [System.Uri]::UnescapeDataString($baseUri.MakeRelativeUri($hostUri).ToString()) -replace '/', '\'
New-Item -ItemType Directory -Force $OutputPath | Out-Null

$csproj = @"
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>$Name</AssemblyName>
    <RootNamespace>$Name</RootNamespace>
  </PropertyGroup>

  <ItemGroup>
    <None Update="plugin.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="$relativeHost">
      <Private>false</Private>
    </ProjectReference>
  </ItemGroup>

</Project>
"@
Set-Content -Path (Join-Path $OutputPath ($Name + '.csproj')) -Value $csproj -Encoding UTF8

$manifest = @"
{
  "Name": "$Name",
  "Version": "0.1.0",
  "Author": "$Author",
  "Description": "$Description",
  "EntryType": "$Name.${Name}Plugin",
  "ApiVersion": 6,
  "MinimumServerVersion": "0.9.0",
  "Dependencies": [],
  "Permissions": [ "chat" ]
}
"@
Set-Content -Path (Join-Path $OutputPath 'plugin.json') -Value $manifest -Encoding UTF8

$source = @"
using ValleyRain;

namespace $Name;

/// <summary>Minimal plugin: registers one command. Run with tools/run-plugin.ps1.</summary>
public sealed class ${Name}Plugin : IValleyPlugin
{
    public string Name => "$Name";
    public string Version => "0.1.0";
    public string Author => "$Author";

    public void Initialize(IPluginContext context)
    {
        context.RegisterCommand(
            "$($Name.ToLowerInvariant())",
            "$($Name.ToLowerInvariant())",
            "$Name hello command.",
            ctx => ctx.Reply("Hello from $Name!"),
            CommandPermission.Player);
    }

    public void Shutdown()
    {
    }
}
"@
Set-Content -Path (Join-Path $OutputPath ($Name + '.cs')) -Value $source -Encoding UTF8

Write-Host "Created $OutputPath"
Write-Host "  dotnet build `"$OutputPath\$Name.csproj`" -c Release"
Write-Host "  .\tools\run-plugin.ps1 -Project `"$OutputPath`""
