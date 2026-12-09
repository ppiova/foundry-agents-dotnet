# Creates the API keys for the inventory MCP server and the orders API, once per azd environment.
# The keys go to the Container Apps as secrets and to Foundry connections. The agent never sees them.
$values = azd env get-values --output json | ConvertFrom-Json
foreach ($name in 'INVENTORY_API_KEY', 'ORDERS_API_KEY') {
    if (-not $values.$name) {
        $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        azd env set $name ([Convert]::ToHexString($bytes).ToLowerInvariant()) | Out-Null
        Write-Host "Created $name"
    }
}
