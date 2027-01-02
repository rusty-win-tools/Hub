function Get-WinUIPayloadVersion([string]$Root, [string]$Architecture) {
    foreach ($file in 'Hub.dll', 'Hub.pri', 'Hub.runtimeconfig.json', 'Hub.deps.json',
        'hostfxr.dll', 'hostpolicy.dll', 'Microsoft.UI.Xaml.Controls.pri', 'Microsoft.WindowsAppRuntime.pri',
        'App.ico', 'Logo.png', 'LICENSE', 'README.md', 'docs\images\banner.svg', 'docs\images\icon.svg') {
        if (!(Test-Path -LiteralPath "$Root\$file" -PathType Leaf) -or !(Get-Item -LiteralPath "$Root\$file").Length) {
            throw "Missing or empty file in the $Architecture WinUI package: $file"
        }
    }

    $machine = @{ x64 = 0x8664; arm64 = 0xaa64 }[$Architecture]
    foreach ($file in 'Hub.exe', 'rusty-hub-engine.exe', 'coreclr.dll', 'Microsoft.UI.Xaml.dll', 'Microsoft.WindowsAppRuntime.dll') {
        $reader = [IO.BinaryReader]::new([IO.File]::OpenRead("$Root\$file"))
        try {
            # The PE signature and COFF machine field follow the offset at DOS header byte 0x3c.
            $reader.BaseStream.Position = 0x3c
            $reader.BaseStream.Position = $reader.ReadUInt32()
            if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $machine) {
                throw "Expected a native Windows $Architecture binary: $file"
            }
        } finally { $reader.Dispose() }
    }

    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo("$Root\Hub.exe")
    $version = $info.ProductVersion
    $deps = Get-Content -LiteralPath "$Root\Hub.deps.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($info.ProductName -cne 'Hub' -or $version -notmatch '^[1-9]\d*\.\d+\.\d+$' -or
        $info.FileVersion -cne "$version.0" -or !$deps.libraries.ContainsKey("Hub/$version") -or
        $deps.runtimeTarget.name -notlike "*/win-$Architecture") {
        throw "Invalid Hub version or runtime in the $Architecture package."
    }
    $config = Get-Content -LiteralPath "$Root\Hub.runtimeconfig.json" -Raw | ConvertFrom-Json -AsHashtable
    $frameworks = $config.runtimeOptions.includedFrameworks
    $packages = $deps.targets[$deps.runtimeTarget.name]
    if ($frameworks.name -notcontains 'Microsoft.NETCore.App' -or !$packages) {
        throw 'Expected a self-contained .NET runtime.'
    }
    foreach ($framework in $frameworks) {
        $pack = "runtimepack.$($framework.name).Runtime.win-$Architecture/$($framework.version)"
        if (!$packages.ContainsKey($pack)) { throw "Missing runtime package in dependency manifest: $pack" }
    }
    return $version
}
