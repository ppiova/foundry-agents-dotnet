<#
.SYNOPSIS
  Creates the gulfwind-toolbox in the Foundry project: one versioned toolbox with the inventory
  MCP server, the orders API (OpenAPI) and the product guides (file search).

.DESCRIPTION
  Run after `azd provision` and `azd deploy inventory-mcp orders-api`, and before you deploy the agent.
  1. Uploads knowledge/*.md to a vector store (once; reused on later runs).
  2. Stores each API key in a Foundry connection. The keys never reach the agent.
  3. Creates a new immutable toolbox version and makes it the default.
  Safe to run again: every run creates a new version and publishes it.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$envValues = azd env get-values --output json --cwd $root | ConvertFrom-Json
foreach ($name in 'FOUNDRY_PROJECT_ENDPOINT', 'AZURE_AI_PROJECT_ID', 'INVENTORY_MCP_URL', 'INVENTORY_API_KEY', 'ORDERS_API_URL', 'ORDERS_API_KEY') {
    if (-not $envValues.$name) { throw "$name is not set. Run azd provision first." }
}
$project = $envValues.FOUNDRY_PROJECT_ENDPOINT.TrimEnd('/')
$projectId = $envValues.AZURE_AI_PROJECT_ID
$toolbox = 'gulfwind-toolbox'

$token = (azd auth token --scope https://ai.azure.com/.default --output json | ConvertFrom-Json).token
$headers = @{ Authorization = "Bearer $token" }

# 1. Product guides: a vector store for the file_search tool.
$storeId = $envValues.PRODUCT_GUIDES_VECTOR_STORE_ID
if (-not $storeId) {
    $fileIds = foreach ($doc in Get-ChildItem (Join-Path $root 'knowledge') -Filter *.md) {
        (Invoke-RestMethod -Method Post -Uri "$project/openai/v1/files" -Headers $headers `
            -Form @{ purpose = 'assistants'; file = $doc }).id
    }
    $body = @{ name = 'gulfwind-product-guides'; file_ids = @($fileIds) } | ConvertTo-Json
    $store = Invoke-RestMethod -Method Post -Uri "$project/openai/v1/vector_stores" -Headers $headers -ContentType 'application/json' -Body $body
    while ($store.status -eq 'in_progress') {
        Start-Sleep -Seconds 2
        $store = Invoke-RestMethod -Uri "$project/openai/v1/vector_stores/$($store.id)" -Headers $headers
    }
    if ($store.status -ne 'completed') { throw "Vector store status: $($store.status)" }
    $storeId = $store.id
    azd env set PRODUCT_GUIDES_VECTOR_STORE_ID $storeId --cwd $root | Out-Null
    Write-Host "Product guides indexed: $($store.file_counts.completed) files in $storeId"
}

# 2. Credentials live in Foundry connections, keyed by the HTTP header the services expect.
$common = @('--project-endpoint', $project, '--force', '--output', 'json', '--cwd', $root)
azd ai connection create gulfwind-inventory-mcp --kind remote-tool --target $envValues.INVENTORY_MCP_URL `
    --auth-type custom-keys --custom-key "x-api-key=$($envValues.INVENTORY_API_KEY)" @common | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Creating the gulfwind-inventory-mcp connection failed.' }
azd ai connection create gulfwind-orders-api --kind custom-keys --target $envValues.ORDERS_API_URL `
    --auth-type custom-keys --custom-key "x-api-key=$($envValues.ORDERS_API_KEY)" @common | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Creating the gulfwind-orders-api connection failed.' }

# 3. The toolbox: three kinds of tools behind one MCP endpoint.
# Every OpenAPI tool result echoes the tool configuration, spec included, back to the model.
# Keep the spec lean: drop tags and error response bodies.
$spec = Invoke-RestMethod -Uri "$($envValues.ORDERS_API_URL)/openapi.json" | ConvertTo-Json -Depth 100 | ConvertFrom-Json -AsHashtable
$spec.Remove('tags')
foreach ($path in $spec.paths.Values) {
    foreach ($operation in $path.Values) {
        $operation.Remove('tags')
        foreach ($code in @($operation.responses.Keys)) { if ($code -ne '200') { $operation.responses[$code].Remove('content') } }
    }
}
$definition = @{
    description = 'Gulfwind Outfitters: inventory (MCP), restock orders (OpenAPI) and product guides (file search).'
    tools = @(
        @{
            type = 'mcp'
            server_label = 'inventory'
            project_connection_id = 'gulfwind-inventory-mcp'
            allowed_tools = @('list_products', 'get_stock', 'list_low_stock')   # an allow list, not "whatever the server adds"
            require_approval = 'never'                                           # read-only tools
        }
        @{
            type = 'openapi'
            openapi = @{
                name = 'orders'
                description = 'Gulfwind restock orders. New orders are always drafts.'
                spec = $spec
                auth = @{ type = 'project_connection'; security_scheme = @{ project_connection_id = "$projectId/connections/gulfwind-orders-api" } }
            }
        }
        @{
            type = 'file_search'
            name = 'product_guides'
            vector_store_ids = @($storeId)   # top level: the nested file_search.vector_store_ids shape is stored but not used at run time
            max_num_results = 5
        }
    )
}
$version = (Invoke-RestMethod -Method Post -Uri "$project/toolboxes/$toolbox/versions?api-version=v1" -Headers $headers `
    -ContentType 'application/json' -Body ($definition | ConvertTo-Json -Depth 100)).version
azd ai toolbox publish $toolbox $version --project-endpoint $project --cwd $root | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Publishing $toolbox version $version failed." }

Write-Host "$toolbox version $version is now the default."
Write-Host "MCP endpoint: $project/toolboxes/$toolbox/mcp?api-version=v1"
