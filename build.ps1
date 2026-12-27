[CmdletBinding()]
param([string]$Output="邻屏.exe",[switch]$Test)
& (Join-Path $PSScriptRoot "build-keyboard.ps1") -Output $Output -Test:$Test