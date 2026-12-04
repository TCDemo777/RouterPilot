[CmdletBinding()]
param(
    [string] $BaseRevision = "HEAD"
)

$ErrorActionPreference = "Stop"
$repoRoot = (git rev-parse --show-toplevel).Trim()
Set-Location $repoRoot

$changed = @(git diff --name-only $BaseRevision -- '*.cs')
$untracked = @(git ls-files --others --exclude-standard -- '*.cs')
$files = @($changed + $untracked | Sort-Object -Unique | Where-Object { $_ -and (Test-Path $_) })
if ($files.Count -eq 0) {
    Write-Output "Quality gates: no changed C# files."
    exit 0
}

$failures = [System.Collections.Generic.List[string]]::new()
foreach ($file in $files) {
    $text = Get-Content -LiteralPath $file -Raw
    $isHarness = $file -match '(^|[/\\])[^/\\]*Harness[/\\]'

    if ($text -match '(?m)^\s*catch\s*\(\s*Exception\s*\)\s*\{\s*\}') {
        $failures.Add("$file contains an empty broad catch(Exception) block.")
    }

    if (-not $isHarness -and $text -match '(?im)\b[A-Za-z_]\w*(?:Task|Async|Work)\.Result\b|\b(?:task|pending|operation|work)\.Result\b|\.GetAwaiter\(\)\.GetResult\(\)|\.Wait\s*\(\s*\)') {
        $failures.Add("$file contains blocking async access (.Result/.Wait()).")
    }

    foreach ($match in [regex]::Matches($text, '(?m)^\s*(?:public|private|internal|protected)?\s*async\s+void\s+(\w+)\s*\(')) {
        $methodName = $match.Groups[1].Value
        $isFrameworkCallback = $methodName -match '(Click|Loaded|Unloaded|LoadingRow|SelectionChanged|IsVisibleChanged|Tick|Closed|Startup|Closing|Changed|Requested)$' -or
            $methodName -match '(PreviewMouse|Mouse|PreviewKey|Key|Touch|Drag).*(Down|Up|Move|Enter|Leave|Drop)$'
        if (-not $isFrameworkCallback) {
            $failures.Add("$file contains non-event async void method '$methodName'.")
        }
    }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Error $_ }
    exit 1
}

Write-Output ("Quality gates passed for {0} changed C# file(s)." -f $files.Count)
