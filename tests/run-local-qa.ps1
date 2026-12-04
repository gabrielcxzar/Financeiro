param([Parameter(Mandatory)][string]$PostgresBin)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$postgres = (Resolve-Path -LiteralPath $PostgresBin).Path
$qa = Join-Path ([IO.Path]::GetTempPath()) ('finflow-qa-' + [guid]::NewGuid().ToString('N'))
$data = Join-Path $qa 'data'
$passwordFile = Join-Path $qa 'bootstrap-password'
$pgCtl = Join-Path $postgres 'pg_ctl.exe'
$psql = Join-Path $postgres 'psql.exe'
$api = $null
$web = $null
$postgresStarted = $false
$savedEnvironment = @{}

function Set-QaEnvironment([string]$Name, [string]$Value) {
    if (!$savedEnvironment.ContainsKey($Name)) {
        $savedEnvironment[$Name] = [Environment]::GetEnvironmentVariable($Name, 'Process')
    }
    [Environment]::SetEnvironmentVariable($Name, $Value, 'Process')
}

function Get-LocalPort {
    $listener = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback), 0
    $listener.Start()
    try { return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}

function Wait-ForQaEndpoint($Process, [string]$Uri, [int]$Status, [hashtable]$Headers = @{}) {
    $until = (Get-Date).AddMinutes(1)
    while ((Get-Date) -lt $until -and !$Process.HasExited) {
        try {
            $response = Invoke-WebRequest -UseBasicParsing $Uri -Headers $Headers -MaximumRedirection 0 -TimeoutSec 2
            if ([int]$response.StatusCode -eq $Status) { return }
        } catch { Start-Sleep -Milliseconds 500 }
    }
    throw "Processo de QA não respondeu em $Uri. Veja os logs em $qa."
}

function New-QaSecret { return [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N') }

Push-Location $repo
try {
    New-Item -ItemType Directory -Path $qa | Out-Null
    $pgPort = Get-LocalPort
    $admin = New-QaSecret
    $rolePassword = New-QaSecret
    $proof = [guid]::NewGuid().ToString('N')
    try {
        Set-Content -LiteralPath $passwordFile -Encoding Ascii -Value $admin
        & (Join-Path $postgres 'initdb.exe') -D $data -U postgres --encoding=UTF8 --locale=C --auth=scram-sha-256 "--pwfile=$passwordFile" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Falha ao inicializar o PostgreSQL de QA.' }
    } finally { if (Test-Path -LiteralPath $passwordFile) { Remove-Item -LiteralPath $passwordFile } }

    Add-Content -LiteralPath (Join-Path $data 'postgresql.conf') -Encoding Ascii -Value @("listen_addresses = '127.0.0.1'", "port = $pgPort")
    & $pgCtl start -D $data -l (Join-Path $qa 'postgres.log') -w
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao iniciar o PostgreSQL de QA.' }
    $postgresStarted = $true
    Set-QaEnvironment 'PGPASSWORD' $admin
    Set-QaEnvironment 'PGHOSTADDR' '127.0.0.1'
    Set-QaEnvironment 'PGSSLMODE' 'disable'
    Set-QaEnvironment 'PGOPTIONS' $null
    Set-QaEnvironment 'PGSERVICE' $null
    $bootstrap = @"
CREATE ROLE finflow_qa_runner LOGIN CREATEDB PASSWORD '$rolePassword';
CREATE DATABASE finflow_qa_http OWNER finflow_qa_runner;
CREATE SCHEMA finflow_qa;
CREATE TABLE finflow_qa.instance (proof text NOT NULL);
INSERT INTO finflow_qa.instance VALUES ('$proof');
GRANT USAGE ON SCHEMA finflow_qa TO finflow_qa_runner;
GRANT SELECT ON finflow_qa.instance TO finflow_qa_runner;
"@
    $bootstrap | & $psql -X -w -h 127.0.0.1 -p $pgPort -U postgres -d postgres -v ON_ERROR_STOP=1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao configurar o papel e a identificação de QA.' }
    Set-QaEnvironment 'PGPASSWORD' $null
    $admin = $null
    $bootstrap = $null
    $connection = "Host=127.0.0.1;Port=$pgPort;Username=finflow_qa_runner;Password=$rolePassword;SSL Mode=Disable"

    dotnet build MyFinance.sln --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build da API falhou.' }

    $apiDir = Join-Path $qa 'api'
    Copy-Item -LiteralPath (Join-Path $repo 'MyFinance.API\bin\Debug\net8.0') -Destination $apiDir -Recurse
    $apiUrl = "http://127.0.0.1:$(Get-LocalPort)"
    $webUrl = "http://127.0.0.1:$(Get-LocalPort)"
    Set-QaEnvironment 'PORT' $null
    Set-QaEnvironment 'ASPNETCORE_ENVIRONMENT' 'Development'
    Set-QaEnvironment 'DOTNET_ENVIRONMENT' 'Development'
    Set-QaEnvironment 'ASPNETCORE_URLS' $apiUrl
    Set-QaEnvironment 'ASPNETCORE_HTTPS_PORT' $null
    Set-QaEnvironment 'ConnectionStrings__DefaultConnection' "$connection;Database=finflow_qa_http"
    Set-QaEnvironment 'AppSettings__Token' (New-QaSecret)
    Set-QaEnvironment 'McpOAuth__ClientId' $null
    Set-QaEnvironment 'GmailIntegration__Enabled' 'false'
    Set-QaEnvironment 'BRAPI_API_KEY' $null
    Set-QaEnvironment 'Cors__AllowedOrigins__0' $webUrl
    Set-QaEnvironment 'RunSchemaBootstrap' 'true'
    Set-QaEnvironment 'FinFlowLocalQaProof' $proof
    $api = Start-Process dotnet.exe -ArgumentList 'MyFinance.API.dll' -WorkingDirectory $apiDir -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $qa 'api.out') -RedirectStandardError (Join-Path $qa 'api.err')
    Wait-ForQaEndpoint $api "$apiUrl/health/local-qa" 204 @{ 'X-FinFlow-QA-Proof' = $proof }

    $email = "qa-$([guid]::NewGuid().ToString('N'))@finflow.invalid"
    $userPassword = (New-QaSecret) + 'A1!'
    Set-QaEnvironment 'FINFLOW_POSTGRES_TEST_URL' "$connection;Database=postgres"
    Set-QaEnvironment 'FINFLOW_LOCAL_QA_PROOF' $proof
    Set-QaEnvironment 'FINFLOW_TEST_BASE_URL' $apiUrl
    Set-QaEnvironment 'FINFLOW_TEST_EMAIL' $email
    Set-QaEnvironment 'FINFLOW_TEST_PASSWORD' $userPassword
    Set-QaEnvironment 'FINFLOW_E2E_EMAIL' $email
    Set-QaEnvironment 'FINFLOW_E2E_PASSWORD' $userPassword
    Set-QaEnvironment 'FINFLOW_E2E_API_URL' $apiUrl
    Set-QaEnvironment 'FINFLOW_E2E_BASE_URL' $webUrl
    Set-QaEnvironment 'VITE_API_URL' "$apiUrl/api"
    Set-QaEnvironment 'PLAYWRIGHT_HTML_OUTPUT_DIR' (Join-Path $qa 'playwright-report')

    dotnet test tests/backend/Finflow.Api.LogicTests/Finflow.Api.LogicTests.csproj --logger 'console;verbosity=minimal'
    $logicResult = $LASTEXITCODE
    dotnet test tests/backend/Finflow.Api.ContractTests/Finflow.Api.ContractTests.csproj --logger 'console;verbosity=minimal'
    $contractResult = $LASTEXITCODE

    npm.cmd --prefix MyFinance.Web run build
    $webBuildResult = $LASTEXITCODE
    $webDir = Join-Path $repo 'MyFinance.Web'
    $webPort = ([uri]$webUrl).Port
    $web = Start-Process node.exe -ArgumentList "node_modules/vite/bin/vite.js --host 127.0.0.1 --port $webPort --strictPort" `
        -WorkingDirectory $webDir -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $qa 'web.out') `
        -RedirectStandardError (Join-Path $qa 'web.err')
    Wait-ForQaEndpoint $web $webUrl 200
    npm.cmd --prefix tests/frontend test -- --output (Join-Path $qa 'playwright-results')
    $browserResult = $LASTEXITCODE

    "Resultados de QA: lógica=$logicResult contratos=$contractResult build web=$webBuildResult Playwright=$browserResult"
    if ($logicResult -ne 0 -or $contractResult -ne 0 -or $webBuildResult -ne 0 -or $browserResult -ne 0) {
        throw 'Uma ou mais verificações de QA falharam.'
    }
} finally {
    foreach ($process in @($web, $api)) { if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id } }
    if ($postgresStarted) { & $pgCtl stop -D $data -m fast -w }
    foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
    Pop-Location
    "Artefatos sintéticos de QA: $qa"
}
