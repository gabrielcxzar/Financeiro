# Base de Testes

Esta pasta contem apenas novos artefatos de teste e validacao. Nenhum arquivo de producao foi alterado para suportar esta base.

## Estrutura

- `backend/Finflow.Api.ContractTests`
  - testes xUnit que exercitam a API via HTTP real
- `frontend`
  - testes E2E com Playwright para login e dashboard
- `run-backend-tests.ps1`
- `run-frontend-tests.ps1`

## Premissas

Use o [roteiro local de QA](run-local-qa.ps1) para executar as suítes com PostgreSQL e login. Ele cria um cluster novo em loopback, aplica as migrations no banco sintético e gera as credenciais de cada execução. Veja o [guia de ambiente](../docs/AMBIENTE_DESENVOLVIMENTO.md#testes-e-isolamento).

```powershell
$postgres = Join-Path $env:LOCALAPPDATA 'FinFlow\tools\postgresql-17.12\pgsql\bin'
.\tests\run-local-qa.ps1 -PostgresBin $postgres
```

- Alguns contratos criam e apagam contas, categorias, transações, recorrências e posições. A suíte exige endereço de loopback e a prova de que a API iniciou com o banco sintético da execução.
- Os testes de lógica usam EF Core InMemory por padrão. A variante PostgreSQL verifica a identidade da instância antes de criar bancos com nomes descartáveis.

## Execucao do back-end

Para executar somente a lógica em memória e listar os contratos sem realizar chamadas HTTP:

```powershell
dotnet test .\tests\backend\Finflow.Api.LogicTests\Finflow.Api.LogicTests.csproj
dotnet test .\tests\backend\Finflow.Api.ContractTests\Finflow.Api.ContractTests.csproj --list-tests
```

## Execucao do front-end

Entre na pasta `tests/frontend`, instale as dependencias e rode:

```powershell
npm.cmd install --no-package-lock
npm.cmd exec -- playwright install chromium
npm.cmd test
```

Variaveis esperadas:

- `FINFLOW_E2E_BASE_URL`
- `FINFLOW_E2E_EMAIL`
- `FINFLOW_E2E_PASSWORD`

## Cobertura alvo

Back-end:

- Auth
- Accounts
- Categories
- Budgets
- Transactions
- Recurring
- Users
- Import
- FII Holdings
- Tesouro

Front-end:

- fluxo de login
- carregamento do dashboard
- ausencia de erro de timeout logo apos autenticacao

## Confidence

### Alta

As variáveis, o comportamento de escrita e as condições de execução das suítes foram conferidos no código.

### Média

O ambiente QA deve ser verificado em cada execução.

### Baixa

Nenhuma inferência adicional.

## Validação Humana Necessária

Confirme a origem dos binários PostgreSQL. O roteiro cria as credenciais sintéticas e valida o destino antes da execução autenticada.

