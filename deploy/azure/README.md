# Deploying LoreTest to Azure (Free Tier)

This folder deploys the **exact same** `ghcr.io/tonyclarke999-wq/loretest` container image used for Standalone Docker onto Azure using Bicep:

- **Azure Container Apps** (Consumption plan, scales to 0 when idle — always-free monthly grant)
- **Azure SQL Database** (`useFreeLimit: true`, `AutoPause` — always-free tier)
- **Azure Storage Account** (private `bug-attachments` Blob container)
- **Optional Azure Key Vault** + System-Assigned Managed Identity (`Key Vault Secrets User`)
- **Optional Entra ID SSO** (`Authentication__EntraId__Enabled=true`)

## Manual Deployment (Azure CLI)

```bash
az login
az group create --name rg-loretest-test --location uksouth

# Copy parameters.example.json -> parameters.local.json and fill in real secrets (do NOT commit parameters.local.json)
az deployment group create \
  --resource-group rg-loretest-test \
  --template-file deploy/azure/main.bicep \
  --parameters @deploy/azure/parameters.local.json
```

## Automated Deployment (GitHub Actions)

Run the **Deploy to Azure** workflow (`.github/workflows/deploy-azure.yml`) via **Actions → Deploy to Azure → Run workflow** after configuring the `azure-test` GitHub Environment secrets:

- `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` (for OIDC `azure/login@v2`)
- `AZURE_RESOURCE_GROUP`
- `AZURE_SQL_ADMIN_PASSWORD`
- `LORETEST_JWT_SECRET`
- *(Optional)* `ENTRA_TENANT_ID`, `ENTRA_CLIENT_ID`, `ENTRA_CLIENT_SECRET`
