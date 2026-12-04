# Ambiente de desenvolvimento do FinFlow

O FinFlow tem uma API ASP.NET Core 8 com EF Core 8 e Npgsql, uma SPA/PWA React 18 com Vite 7 e PostgreSQL. A API integra Gmail para anexos OFX, Tesouro Transparente para taxas do Tesouro Direto e brapi para cotações. O servidor MCP do FinFlow usa OAuth com OpenIddict e oferece consultas financeiras somente leitura para o usuário autenticado.

## Ferramentas no Windows

| Ferramenta | Versão e instalação |
|---|---|
| Git e GitHub CLI | `winget install --id Git.Git -e` e `winget install --id GitHub.cli -e`. Use Git Credential Manager ou o chaveiro do `gh`. |
| .NET SDK | 8.0 x64, com runtimes .NET e ASP.NET Core 8. `winget install --id Microsoft.DotNet.SDK.8 -e`. |
| EF Core CLI | 8.0.30, fixado no manifesto local `.config/dotnet-tools.json` para corresponder ao pacote Design da API. |
| Node.js e npm | Use Node 22.12 ou posterior da série 22. Vite 7 também aceita Node 20 a partir de 20.19. A combinação usada nesta máquina é Node 22.18.0 e npm 10.9.3. Instale a série 22 pelo site oficial e use o npm incluído. |
| Neon CLI | `npm.cmd install --global neon` conforme a documentação atual, ou use a instalação oficial `neonctl` existente com seus comandos equivalentes. No Windows, use o shim `.cmd` quando o `.ps1` for bloqueado pela política local. |
| Cliente PostgreSQL | Baixe o ZIP x64 da EDB, valide o SHA-256 publicado e extraia `psql.exe` e as DLLs do mesmo diretório `pgsql/bin` em uma pasta de ferramentas por usuário. Adicione essa pasta ao `Path` de usuário. Ajuste a versão ao servidor se também for instalar utilitários de backup. |
| Render CLI | `winget install --id render.cli -e`. A versão 2.36.0 reconhece os subcomandos deste guia. |
| Playwright | Instale no diretório `tests/frontend` e baixe o Chromium pela CLI local. A dependência declarada é `^1.54.2` e o diretório não tem lockfile. |
| Docker e Python | Docker é opcional para reproduzir a imagem do Render localmente. Python é opcional para análise de arquivos. O build normal usa .NET e Node. |

```powershell
dotnet tool restore
dotnet ef --version

dotnet --list-sdks
dotnet --list-runtimes
node --version
npm.cmd --version
psql --version
```

Para instalar somente o cliente PostgreSQL, substitua a URL abaixo pela versão x64 exibida na página da EDB se precisar de outra versão. Use a URL de SHA-256 correspondente à do ZIP.

```powershell
$url = 'https://get.enterprisedb.com/postgresql/postgresql-17.12-2-windows-x64-binaries.zip'
$zip = Join-Path $env:TEMP 'finflow-postgresql-17.12.zip'
$target = Join-Path $env:LOCALAPPDATA 'FinFlow\tools\postgresql-17.12'
Invoke-WebRequest -UseBasicParsing $url -OutFile $zip
$hashText = (Invoke-WebRequest -UseBasicParsing "$url.sha256").Content
$expected = [regex]::Match($hashText, '(?i)\b[0-9a-f]{64}\b').Value
if (!$expected -or (Get-FileHash $zip -Algorithm SHA256).Hash -ine $expected) {
    throw 'SHA-256 do arquivo PostgreSQL não confere'
}
New-Item -ItemType Directory -Path $target -Force | Out-Null
$clientFiles = @(tar.exe -tf $zip | Where-Object { $_ -match '^pgsql/bin/(?:psql\.exe|[^/]+\.dll)$' })
tar.exe -xf $zip -C $target @clientFiles
if ($LASTEXITCODE -ne 0) { throw 'Falha ao extrair o cliente PostgreSQL' }
& (Join-Path $target 'pgsql\bin\psql.exe') --version
```

Após alterar o `Path`, abra outro terminal ou acrescente o diretório recém-instalado ao `Path` do processo corrente. Para HTTPS local, verifique `dotnet dev-certs https --check --trust` e, se necessário, execute `dotnet dev-certs https --trust` e aceite a confirmação do Windows. O smoke test HTTP em loopback não exige confiar nesse certificado.

[GitHub CLI](https://cli.github.com/manual/gh_auth_login) · [.NET 8](https://dotnet.microsoft.com/download/dotnet/8.0) · [EF Core CLI](https://learn.microsoft.com/en-us/ef/core/cli/dotnet) · [Node.js](https://nodejs.org/en/download) · [Vite](https://vite.dev/guide/) · [Neon CLI](https://neon.com/docs/cli/install) · [PostgreSQL para Windows](https://www.postgresql.org/download/windows/) · [Binários e checksums EDB](https://www.enterprisedb.com/download-postgresql-binaries) · [Render CLI](https://render.com/docs/cli) · [Playwright](https://playwright.dev/docs/browsers)

## GitHub

O `origin` auditado é `https://github.com/gabrielcxzar/Financeiro`, com branch principal `main`. O GitHub reportou visibilidade pública na auditoria. Para verificar outra instalação, confirme primeiro o remote e a identidade autenticada.

```powershell
gh auth status
gh repo view gabrielcxzar/Financeiro --json visibility,viewerPermission,defaultBranchRef
git status --short --branch
git fetch origin
git rev-list --left-right --count HEAD...origin/main
git pull --ff-only origin main
gh pr list -R gabrielcxzar/Financeiro --state all --limit 5
gh workflow list -R gabrielcxzar/Financeiro --all
```

Faça `gh auth login --hostname github.com --git-protocol https --web` se faltar autenticação. Se o Git ainda precisar usar a identidade do `gh`, execute `gh auth setup-git --hostname github.com`. Evite autenticação com token gravado em URL, script ou histórico. Confira a permissão por `viewerPermission` e consulte regras da branch antes de uma operação de escrita. Se um `pull` for interrompido por arquivos não rastreados, preserve os arquivos indicados em um diretório fora do checkout e repita o fast-forward.

## Banco e configuração local

A configuração ativa do Render e a consulta em produção confirmaram PostgreSQL 18 no Neon, banco `neondb`. Referências a Supabase em documentos antigos descrevem a hospedagem anterior. A API lê `ConnectionStrings__DefaultConnection` e usa Npgsql. Para configurar um ambiente novo com validação de hostname, o formato é `Host=...;Port=5432;Database=...;Username=...;Password=...;SSL Mode=VerifyFull`. Confirme o hostname, certificado, branch, banco e papel antes de conectar. Use o endpoint direto para diagnóstico de sessão e operações EF autorizadas. A configuração de produção pertence ao Render.

Autentique-se no Neon pelo navegador com `neon login`, `neonctl auth` ou `neon.cmd auth`, conforme a versão instalada. A CLI 2.x usa `neon.cmd orgs list` e `neon.cmd projects list --org-id <id>`. Com o projeto identificado, use `neon.cmd branches list --project-id <id>`, `neon.cmd api /projects/<id>/endpoints`, `neon.cmd databases list --project-id <id> --branch <nome-ou-id>` e `neon.cmd roles list --project-id <id> --branch <nome-ou-id>`. A autorização da conta Neon e os privilégios do papel PostgreSQL são verificações independentes.

O inventário confirmou o projeto `Finflow` (`raspy-firefly-63097513`), região `aws-us-east-1`, no plano Free. A branch `production` (`br-orange-sunset-atkpz4a4`) contém `neondb` e o endpoint de leitura e escrita usado pelo Render. Os dois backups e o ensaio de outubro estão arquivados. O roteiro de QA usa um cluster local sem dados de produção e sem provisionamento no Neon.

- Para as suítes de escrita, use o PostgreSQL local descartável descrito abaixo. O processo cria o schema a partir das migrations e gera novos dados sintéticos. Antes de qualquer provisionamento no Neon, confira o plano, o limite de branches e o projeto do FinFlow. O QA local não cria recursos pagos ou cópias do banco de produção.
- Para diagnóstico de produção, use um papel com `CONNECT`, `USAGE` no schema e `SELECT` nas tabelas pertinentes. Para importação pelo produto, use a conta FinFlow e a autorização da API. Para escrita SQL autorizada, use um papel com DML restrito às tabelas envolvidas. Migrations precisam de privilégios de DDL apropriados ao schema e aos objetos.
- Injete `ConnectionStrings__DefaultConnection` e `AppSettings__Token` só no processo que executa a API, usando um cofre local ou o mecanismo seguro aprovado no ambiente. O projeto não declara `UserSecretsId`, então o `dotnet user-secrets` sem habilitação explícita não é fonte de configuração deste checkout. A configuração renderizada do frontend é pública por construção. Use `VITE_API_URL` para a URL da API com sufixo `/api` e mantenha os valores secretos no backend.
- Configure `RunSchemaBootstrap=false` para o primeiro start e para smoke tests. Em `Development`, o padrão do código pode aplicar migrations automaticamente. O registro do cliente MCP no startup também pode gravar no banco se `McpOAuth__ClientId` e `McpOAuth__RedirectUris` estiverem configurados. Mantenha a integração Gmail desligada no smoke e valide os nomes de ambiente no [startup da API](../MyFinance.API/Program.cs).
- O `.gitignore` cobre `.env`, `.neon`, certificados, artefatos Playwright, a pasta `financial-private/` e extensões comuns de extratos e faturas. Como o repositório é público, mantenha extratos reais, relatórios e segredos fora do checkout, inclusive arquivos compactados ou em formatos genéricos. Os testes geram fixtures sintéticas em código.

Para psql, defina `PGHOST`, `PGPORT`, `PGDATABASE` e `PGUSER` com os metadados aprovados. Use o prompt protegido `-W` ou injete a senha para o processo a partir de um cofre, eliminando a variável após o comando. Mantenha connection strings fora dos argumentos e do histórico do terminal. Use `PGSSLMODE=verify-full` e `PGCHANNELBINDING=require`. Se `PGSSLROOTCERT=system` não localizar a CA no Windows, aponte para um bundle confiável, como `mingw64/etc/ssl/certs/ca-bundle.crt` da instalação do Git for Windows. No psql, `\conninfo` confirma TLS entre o cliente e o proxy Neon. Para o diagnóstico, use também `PGOPTIONS='-c default_transaction_read_only=on'`.

```sql
BEGIN READ ONLY;
SELECT current_database(), current_user, current_setting('server_version');
SELECT table_schema, table_name
FROM information_schema.tables
WHERE table_schema = 'public' ORDER BY table_name;
SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId";
SELECT has_schema_privilege(current_user, 'public', 'CREATE') AS can_create_in_public;
ROLLBACK;
```

Para comparar com as migrations do código sem conectar, compile a API e use `dotnet-ef migrations list --no-connect --no-build --project MyFinance.API` com a CLI 8 indicada acima. A [factory de design](../MyFinance.API/Data/DesignTimeAppDbContextFactory.cs) usa uma configuração local própria. Uma execução autorizada no banco deve receber explicitamente o alvo correto e considerar os privilégios do papel. [Neon e TLS](https://neon.com/docs/connect/connect-securely) · [Variáveis libpq](https://www.postgresql.org/docs/current/libpq-envars.html) · [Configuração ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/configuration/)

## Restaurar, compilar e executar

Na raiz do projeto, restaure a API e as duas suítes, que são projetos independentes da solução.

```powershell
dotnet restore MyFinance.sln
dotnet restore tests/backend/Finflow.Api.LogicTests/Finflow.Api.LogicTests.csproj
dotnet restore tests/backend/Finflow.Api.ContractTests/Finflow.Api.ContractTests.csproj
dotnet tool restore
dotnet build MyFinance.sln --no-restore
npm.cmd --prefix MyFinance.Web ci
npm.cmd --prefix MyFinance.Web run build
```

Para executar a API, injete a configuração de desenvolvimento no terminal local, defina `ASPNETCORE_ENVIRONMENT=Development`, `ASPNETCORE_URLS=http://localhost:10000`, `RunSchemaBootstrap=false` e confirme que `PORT` está vazio. Use `dotnet run --project MyFinance.API --no-launch-profile`. Para um smoke de startup, um endpoint PostgreSQL de loopback indisponível permite verificar `GET /swagger/v1/swagger.json` sem conectar a um banco. Para navegar com login, a API precisa do banco isolado já preparado e de uma chave JWT local.

No terminal do frontend, aponte `VITE_API_URL` para `http://localhost:10000/api` e use `npm.cmd --prefix MyFinance.Web run dev`. O Vite escuta em `http://localhost:5173`. Se mudar a origem, revise `Cors__AllowedOrigins__0` na API.

## Testes e isolamento

Para executar toda a validação, extraia também `pgsql/bin`, `pgsql/lib` e `pgsql/share` do ZIP PostgreSQL verificado. Com as dependências npm e o Chromium instalados, rode o script na raiz do projeto.

```powershell
$postgres = Join-Path $env:LOCALAPPDATA 'FinFlow\tools\postgresql-17.12\pgsql\bin'
.\tests\run-local-qa.ps1 -PostgresBin $postgres
```

O script inicia um cluster novo em `127.0.0.1` numa porta livre e cria `finflow_qa_http` com um papel dedicado e senha aleatória. A API verifica o endereço, banco, papel e a identidade gravada no cluster antes de aplicar migrations. Os contratos aceitam somente a API de loopback que passou a verificação de identidade. O Playwright autenticado consulta a mesma prova e bloqueia origens externas. As provas de lógica PostgreSQL verificam o cluster e criam bancos com nomes aleatórios. O roteiro encerra os processos ao final e informa o diretório temporário com artefatos sintéticos.

As validações sem banco também podem rodar separadamente.

```powershell
dotnet test tests/backend/Finflow.Api.LogicTests/Finflow.Api.LogicTests.csproj --no-restore
dotnet test tests/backend/Finflow.Api.ContractTests/Finflow.Api.ContractTests.csproj --list-tests
dotnet tool restore
dotnet ef migrations list --no-connect --no-build --project MyFinance.API
Push-Location tests/frontend
npm.cmd install --no-package-lock
npm.cmd exec -- playwright install chromium
$qaArtifacts = Join-Path $env:TEMP 'finflow-playwright'
$env:PLAYWRIGHT_HTML_OUTPUT_DIR = Join-Path $qaArtifacts 'report'
npm.cmd test -- --output (Join-Path $qaArtifacts 'results')
Pop-Location
```

- A lógica padrão usa EF Core InMemory. `FINFLOW_POSTGRES_TEST_URL` e `FINFLOW_LOCAL_QA_PROOF` são gerados pelo script. A prova é verificada com uma consulta ao cluster antes de qualquer criação de banco. A suíte não exclui bancos.
- `--list-tests` faz descoberta dos contratos sem executar casos. O cenário de login autenticado usa a conta sintética gerada pelo roteiro. Os cenários de campos obrigatórios e do dashboard simulado funcionam sem ela.

[Instruções de testes do repositório](../tests/README.md)

### Pendências técnicas registradas

- ESLint do frontend. A auditoria de preparação registrou 10 erros e 5 avisos. Trate a correção em trabalho separado da importação.
- Dependências npm do frontend. A auditoria registrou 27 ocorrências na árvore completa e 9 na árvore sem dependências de desenvolvimento. Revise as versões e os impactos em uma atualização dirigida do lockfile.

## Render e MCPs

O workspace auditado foi `gabriel's workspace`. A API `my-finance-api` usa `MyFinance.API/Dockerfile` e a porta `PORT` em runtime. O site estático `Financeiro` usa `MyFinance.Web`, `npm install` seguido de `npm run build` e publica `dist`. Ambos têm deploy automático a partir de `main`. Não foi encontrado Blueprint versionado. Confira novos deploys pelo SHA do commit e compare o estado `live` dos dois serviços.

```powershell
render login
render whoami -o text
render workspace current -o text
render services -o text --confirm
render deploys list <id-do-servico> -o text
render logs -r <id-da-api> --limit 20 -o text
```

No navegador, autorize a CLI e selecione o workspace correto. Consulte os nomes da configuração em **Environment** e a função da conta no workspace pelo Dashboard. A API usa `ConnectionStrings__DefaultConnection`, `AppSettings__Token`, `McpOAuth__Issuer` e, em produção com OAuth, certificados de assinatura e criptografia pelas chaves `McpOAuth__SigningCertificatePath` ou `McpOAuth__SigningCertificateBase64`, `McpOAuth__EncryptionCertificatePath` ou `McpOAuth__EncryptionCertificateBase64`, e `McpOAuth__CertificatePassword`. Configure o cliente com `McpOAuth__ClientId` e `McpOAuth__RedirectUris__0` quando aplicável. `BRAPI_API_KEY` configura o provider de cotações. Para Gmail, consulte as chaves e o callback em [Integração Gmail](GMAIL_INTEGRATION.md). O frontend consome `VITE_API_URL`. Ao compartilhar um diagnóstico, copie metadados, contagens e status. Trate URLs de deploy hook e conteúdo bruto de logs como dados sensíveis. [Permissões do Render](https://render.com/docs/team-members)

No Codex, conecte os plugins GitHub e Render à mesma conta e confirme o repositório e o workspace com chamadas de leitura. Use o plugin FinFlow com OAuth e escopo `finflow.read` para leitura financeira. O ECC já oferece skills de terminal, GitHub, segurança e verificação, além do Chrome DevTools MCP para inspeção local. `codex.cmd mcp list` inventaria servidores da configuração local da CLI. Os plugins da sessão podem aparecer somente no catálogo de ferramentas do aplicativo. Se for necessário habilitar MCP do Neon, use o endpoint oficial limitado ao projeto de desenvolvimento e em modo somente leitura. Use psql e um papel restrito para diagnóstico em produção. [Configuração do MCP do FinFlow](FINFLOW_MCP/QUICKSTART.md) · [Render MCP](https://render.com/docs/mcp-server) · [Neon MCP](https://neon.com/docs/ai/neon-mcp-server)

## Importação e conciliação

Identifique as contas e cartões de destino e obtenha os extratos e faturas do período. O upload (`POST /api/import/upload`) aceita OFX, CSV e XLSX. O Gmail pode obter anexos OFX por regras vinculadas a destinos explícitos. Ambas as rotas passam pelo [serviço de importação](../MyFinance.API/Services/StatementImportService.cs). Upload e sincronização já persistem lotes de revisão, portanto dependem de autorização para escrever no ambiente escolhido.

Antes de confirmar, compare período, saldo, total de créditos e débitos e os itens já conciliados. Confira duplicatas, parcelas, transferências internas e pagamentos de fatura. Na revisão, confira se um estorno é um crédito no cartão e se corresponde ao valor e ao ciclo do extrato. O crédito reduz a fatura e o passivo. Ele é registrado fora da receita operacional e não muda a competência da compra original. O [controller de importação](../MyFinance.API/Controllers/ImportController.cs) expõe consulta de lotes, resolução e confirmação. Ao confirmar um lote autorizado, confira os totais e as transações resultantes por leitura. [Operação Gmail e OFX](GMAIL_INTEGRATION.md)

### Procedimento para o fechamento mensal

- Mantenha os arquivos OFX e PDF originais fora do repositório público. Recalcule contagem de lançamentos, créditos, débitos e saldo diretamente desses arquivos antes de criar lotes. Não reutilize estimativas de fechamentos anteriores como totais de controle.
- Quando a fatura estiver em PDF, preserve o original e transcreva cada linha para um CSV aceito pelo importador, com colunas de data, valor assinado, descrição e, quando houver, categoria. Confira a transcrição linha a linha contra o PDF antes do upload; não atribua identificadores bancários artificiais.
- Concilie os itens da prévia com transações e lotes já existentes. FITID protege a reimportação OFX; o hash do arquivo reconhece a mesma cópia exata. OFX e CSV/PDF convertido são fontes diferentes e exigem reconciliação cruzada manual para impedir duplicidades.
- Aplique categoria, descrição e data durante a revisão. Confira pagamentos de fatura como transferências, repasses, compras parceladas e créditos no cartão. Estornos explícitos ficam fora da receita operacional; os outros créditos positivos no cartão exigem revisão antes da confirmação. Cada linha de extrato parcelado representa o valor postado; parcelas futuras são compromissos separados.
- Lotes parcialmente confirmados permanecem pendentes enquanto houver revisão. Resolva o item restante no lote aberto; a confirmação repetida não recria itens já gravados. Preserve transações de competências anteriores e confira saldos, faturas e relatórios depois da confirmação.
- A revisão de importação não grava `reporting_amount`. O sistema preserva e aplica valores existentes nos relatórios, mas uma nova divisão de despesa compartilhada exige um fluxo autorizado de edição que exponha esse campo.
- Registre quitações e atualize compromissos apenas depois de associá-los ao registro e à conta corretos, usando a classificação e os valores fornecidos para aquele fechamento.

### Compatibilidade PostgreSQL

O roteiro de QA já havia sido executado com PostgreSQL 17.12. Em 2026-12-04, a suíte final do candidato foi executada com PostgreSQL 18.7, a versão observada no Neon de produção. Para reproduzir com os binários 18.7 já extraídos em uma máquina, use:

```powershell
$postgres = Join-Path $env:LOCALAPPDATA 'FinFlow\tools\postgresql-18.7\pgsql\bin'
.\tests\run-local-qa.ps1 -PostgresBin $postgres
```

Baixe os binários apenas da [página oficial da EDB](https://www.enterprisedb.com/download-postgresql-binaries) e valide o checksum publicado antes de extrair. Esta verificação não exige branch Neon, cópia de dados reais ou recurso pago.

## Confidence

### Alta

Comandos do repositório, chaves de configuração, fluxo de importação, comportamento de migrations e condições de isolamento conferidos no código. Serviços, branches de deploy e visibilidade do GitHub conferidos nas plataformas.

### Média

Os procedimentos de autenticação e instalação derivam das fontes oficiais vinculadas acima. Configurações de cada conta e ambiente devem ser verificadas na máquina correspondente.

### Baixa

Homologações e papéis PostgreSQL existentes dependem do inventário autenticado do Neon. Privilégios de alteração no Render dependem da função efetiva da conta no workspace.

## Validação Humana Necessária

Aprove os logins de navegador quando as sessões de CLI expirarem. Confirme a identidade e o destino de desenvolvimento ou QA e obtenha do responsável os papéis adequados antes de operações financeiras ou migrations autorizadas.
