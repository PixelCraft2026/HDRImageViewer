<#
.SYNOPSIS
Enables grouped Explorer opens for the portable HDR Image Viewer registration for the current user.
.PARAMETER ViewerExecutable
The full path to the portable build's HdrImageViewer.exe.
#>
param(
    [Parameter(Mandatory)]
    [string]$ViewerExecutable
)

$ErrorActionPreference = 'Stop'
$viewer = Get-Item -LiteralPath $ViewerExecutable
if ($viewer.PSIsContainer -or $viewer.Name -ne 'HdrImageViewer.exe') {
    throw 'Specify the path to HdrImageViewer.exe in the published portable build.'
}

$classes = 'HKCU:\Software\Classes'
$classId = '{B692C483-8107-498A-95A2-DB11D6711D6B}'
$progIds = @('LinYuSen.HDRImageViewer.Local', 'Applications\HdrImageViewer.exe')
$verbs = @($progIds | ForEach-Object { Join-Path $classes "$_\shell\open" } | Where-Object { Test-Path -LiteralPath $_ })
if ($verbs.Count -eq 0) {
    throw 'Register HDR Image Viewer with Windows Open with before enabling grouped opens.'
}

if (-not ('ExplorerAssociationNotification' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ExplorerAssociationNotification
{
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
'@
}

$localServer = Join-Path $classes "CLSID\$classId\LocalServer32"
if (!(Test-Path -LiteralPath $localServer)) {
    $null = New-Item -Path $localServer -Force
}
Set-Item -LiteralPath $localServer -Value ('"{0}" --explorer-open' -f $viewer.FullName)
Set-ItemProperty -LiteralPath $localServer -Name 'ServerExecutable' -Value $viewer.FullName

foreach ($verb in $verbs) {
    $command = Join-Path $verb 'command'
    $dropTarget = Join-Path $verb 'DropTarget'
    if (!(Test-Path -LiteralPath $dropTarget)) {
        $null = New-Item -Path $dropTarget
    }
    Set-ItemProperty -LiteralPath $dropTarget -Name 'CLSID' -Value $classId
    Set-ItemProperty -LiteralPath $verb -Name 'MultiSelectModel' -Value 'Player'
    Set-Item -LiteralPath $command -Value ('"{0}" "%1"' -f $viewer.FullName)
}

[ExplorerAssociationNotification]::SHChangeNotify(0x08000000, 0x1000, [IntPtr]::Zero, [IntPtr]::Zero)
