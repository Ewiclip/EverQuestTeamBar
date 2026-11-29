#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$SourcePath = (Join-Path $PSScriptRoot 'release-history.md')
)
$ErrorActionPreference = 'Stop'

function ConvertTo-RtfText([string]$Text) {
    $escaped = [Text.StringBuilder]::new()
    foreach ($character in $Text.ToCharArray()) {
        $code = [int]$character
        if ($code -eq 9) {
            [void]$escaped.Append('\tab ')
        } elseif ($code -in 92, 123, 125) {
            [void]$escaped.Append('\').Append($character)
        } elseif ($code -ge 32 -and $code -le 126) {
            [void]$escaped.Append($character)
        } else {
            # RTF encodes each UTF-16 code unit as a signed decimal with an ANSI fallback.
            if ($code -gt 32767) { $code -= 65536 }
            [void]$escaped.Append('\u').Append($code).Append('?')
        }
    }
    return $escaped.ToString()
}

$rtf = [Text.StringBuilder]::new()
[void]$rtf.AppendLine('{\rtf1\ansi\ansicpg1252\deff0\uc1{\fonttbl{\f0\fswiss Segoe UI;}}')
$hasVersion = $false
$hasNotes = $false
foreach ($line in [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $SourcePath).Path)) {
    $line = $line.Trim()
    if (!$line -or $line.StartsWith('# ')) { continue }
    if ($line.StartsWith('## ')) {
        $version = ConvertTo-RtfText $line.Substring(3)
        [void]$rtf.AppendLine("\pard\sb160\sa70\keepn\f0\b\fs26 $version\b0\par")
        $hasVersion = $true
    } elseif ($hasVersion -and $line.StartsWith('- ')) {
        $note = ConvertTo-RtfText $line.Substring(2)
        [void]$rtf.AppendLine("\pard\li280\fi-220\tx280\sa55\f0\fs20\bullet\tab $note\par")
        $hasNotes = $true
    } else {
        throw "Expected a version heading or release-note bullet in $SourcePath. Found: $line"
    }
}
if (!$hasNotes) { throw "No version history entries found in $SourcePath." }
[void]$rtf.Append('}')
[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath), $rtf.ToString(), [Text.Encoding]::ASCII)
