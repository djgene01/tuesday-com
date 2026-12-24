# Run locally. Without -Sync this only returns the exact public excerpts for inspection.
param([Parameter(Mandatory)][string]$Root, [switch]$Sync)
$ErrorActionPreference = 'Stop'
$server = Join-Path $Root 'Hr_For_I.T.Blazor.Server'
$page = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $server 'Pages/Landing.razor')
$guide = Get-Content -Encoding UTF8 -LiteralPath (Join-Path $server 'Academy/Content/customer-facing/product-overview.md')
function ConvertTo-PublicCopy([string]$markup) {
    $value = [Net.WebUtility]::HtmlDecode(($markup -replace '<[^>]+>', ' ')) -replace '\s+', ' '
    return $value.Trim()
}
$cards = foreach ($card in [regex]::Matches(($page -replace '(?s)<!--.*?-->|@\*.*?\*@',''), '(?s)<h3\b[^>]*>((?:(?!</h3>).){1,300})</h3>\s*<p\b[^>]*>((?:(?!</p>).){1,2000})</p>')) {
    $heading = ConvertTo-PublicCopy $card.Groups[1].Value
    $copy = ConvertTo-PublicCopy $card.Groups[2].Value
    if ($heading -and $copy -and "$heading $copy" -notmatch '[@{}]') { "## $heading`n$copy" }
}
$benefits = $guide | Where-Object { $_ -match '^- \*\*.+?\*\* .+' -and $_ -notmatch '[@{}]' }
if (!$cards -or !$benefits) { throw 'No product copy found. Check the source layout.' }
$documents = @(
    @{product='HR For I.T';source='Pages/Landing.razor';document=($cards -join "`n`n")}
    @{product='HR For I.T';source='Academy/Content/customer-facing/product-overview.md';document=($benefits -join "`n")}
)
foreach ($doc in $documents) {
    if ($doc.document -match '(?i)password\s*[:=]|api[_ -]?key\s*[:=]|bearer\s+|private key|connectionstring') { throw 'Review sensitive content.' }
    if (!$Sync) { [pscustomobject]$doc; continue }
    if (!$env:TUESDAY_MCP_TOKEN) { throw 'Set TUESDAY_MCP_TOKEN for a Tuesday management agent.' }
    $request = @{jsonrpc='2.0';id=1;method='tools/call';params=@{name='tuesday_import_knowledge';arguments=$doc}} | ConvertTo-Json -Depth 6 -Compress
    $response = Invoke-RestMethod -Method Post -Uri 'https://tuesday.adminsoftware.co.za/api/v1/mcp' -MaximumRedirection 0 -Headers @{Authorization="Bearer $env:TUESDAY_MCP_TOKEN"} -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($request))
    if ($response.error -or $response.result.isError) { throw "Tuesday could not import $($doc.source). Check the source and token." }
    $response.result.structuredContent
}
