# LoreTest - Collaborative QA Testing Platform (v0.8.0)

LoreTest is a modern, web-based platform designed for managing test projects, suites, and cases with integrated bug tracking, **Jira** and **Azure DevOps** sync, and single-image deployment to **Standalone Docker** or **Azure Free Tier**.

📊 **Automated Test Reports**: View live Allure test execution results at [GitHub Pages](https://tonyclarke999-wq.github.io/LoreTest/).  
🔍 **Playwright Trace Viewer**: Inspect test step traces and recordings using [Playwright Trace Viewer](https://trace.playwright.dev/).  
📖 **Looking for API Reference?** Read the complete [REST API Reference & Usage Guide](LoreTest/Docs/api_documentation.md) to explore endpoints, roles, JWT authentication, and code usage examples.  
🛠️ **Installation Guide**: Need step-by-step setup instructions? Read the complete [LoreTest Setup & Installation Guide](LoreTest/Docs/setup_guide.md) to build from source or spin up using Docker Compose.

## 🚀 Quick Start (Docker)

The easiest way to run LoreTest is using Docker Compose.

### Prerequisites
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) installed and running.

### Running the App
1. Create a file named `docker-compose.yml` with the following content:

```yaml
services:
  db:
    image: postgres:16-alpine
    container_name: loretest-db
    environment:
      POSTGRES_DB: loretest
      POSTGRES_USER: postgres
      POSTGRES_PASSWORD: YourSecurePassword
    volumes:
      - loretest-db-data:/var/lib/postgresql/data

  app:
    image: ghcr.io/tonyclarke999-wq/loretest:main
    container_name: loretest-app
    environment:
      - ASPNETCORE_ENVIRONMENT=Production
      - ConnectionStrings__DefaultConnection=Host=db;Port=5432;Database=loretest;Username=postgres;Password=YourSecurePassword
    ports:
      - "5000:8080"
    depends_on:
      - db

volumes:
  loretest-db-data:
```

2. Run the following command in your terminal:
   ```bash
   docker compose up -d
   ```
3. Open your browser and navigate to `http://localhost:5000`.

---

## ☁️ Multi-Target Deployment (Standalone Docker vs. Azure Free Tier)

LoreTest ships as **one container image** (`ghcr.io/tonyclarke999-wq/loretest`) that runs identically across **Standalone Docker** and **Azure** — hosting, database, storage, secrets, and SSO are selected purely via environment variables:

| Environment Variable | Standalone Docker (Default) | Azure Free Tier |
|---|---|---|
| `Database__Provider` | `PostgreSql` | `SqlServer` *(Azure SQL Always-Free)* |
| `Storage__Provider` | `Local` | `AzureBlob` *(private Blob container)* |
| `Storage__Local__RootPath` | `/app/data/uploads` | *(unused)* |
| `Storage__AzureBlob__ConnectionString` | *(unused)* | Storage account connection string |
| `Hosting__BehindReverseProxy` | `false` | `true` *(enables `UseForwardedHeaders`)* |
| `Hosting__DisableHttpsRedirection` | `false` / `true` | `true` *(TLS terminated at ingress)* |
| `Azure__KeyVaultUri` | *(empty — uses env vars)* | Optional `https://<vault>.vault.azure.net/` |
| `Authentication__EntraId__Enabled` | `false` | Optional `true` *(adds Microsoft SSO)* |

### Target 1 — Standalone Docker (`deploy/standalone/`)
1. Copy `deploy/standalone/.env.example` to `deploy/standalone/.env` and set `POSTGRES_PASSWORD` and `JWT_SECRET`.
2. Start LoreTest + PostgreSQL 16:
   ```bash
   docker compose -f deploy/standalone/docker-compose.yml up -d
   ```

### Target 2 — Azure Free Tier (`deploy/azure/`)
Provisions **Azure Container Apps** (Consumption, scale-to-zero), **Azure SQL Database** (Always-Free Serverless with AutoPause), **Azure Blob Storage** (private `bug-attachments` container), and optional **Key Vault** + **Entra ID SSO** using Bicep.
- See **[deploy/azure/README.md](deploy/azure/README.md)** for Azure CLI (`az deployment group create`) and GitHub Actions OIDC setup (`.github/workflows/deploy-azure.yml`).
- **Health probe**: `GET /health` returns `200 {"status":"Healthy"}`.

---

## 📦 Sharing and Distribution

### Method 1: Pulling from Registry (Recommended)
Others can simply pull the latest image from the GitHub Container Registry:
```bash
docker pull ghcr.io/tonyclarke999-wq/loretest:main
```

### Method 2: Offline Distribution (Image Files)
If you need to share the application without internet access:
1. **Export Images**:
   ```powershell
   docker save -o loretest-app.tar ghcr.io/tonyclarke999-wq/loretest:main
   docker save -o postgres.tar postgres:16-alpine
   ```
2. **Import Images** (on the other machine):
   ```powershell
   docker load -i loretest-app.tar
   docker load -i postgres.tar
   ```

### Method 3: Including Demo Data
The images contain the app but not your data. To share a "ready-to-go" demo with your projects and test cases:
1. **Export Data**:
   ```bash
   docker exec -t loretest-db pg_dumpall -c -U postgres > dump.sql
   ```
2. **Import Data**:
   Place the `dump.sql` in the same directory as your `docker-compose.yml` and add this line to the `db` service volumes:
   ```yaml
   volumes:
     - ./dump.sql:/docker-entrypoint-initdb.d/dump.sql
   ```

---

## 🔒 Security & Secret Management

LoreTest is built to be secure by default while remaining trivially simple for strangers to spin up as a demo.

For a detailed breakdown of findings, security threats, architectural recommendations, and validation results, refer to our complete documentation:
* 🛡️ **[Security & Resilience Review Audit Report](LoreTest/Docs/security_review.md)**: Details the active vulnerability assessments and concrete production blueprints (Guide A for rate limiting, Guide B for brute-force lockouts, and Guide C for container security configurations).
* 📝 **[Security Upgrade Walkthrough](LoreTest/Docs/security_upgrade_walkthrough.md)**: Summarizes our exact code modifications, MSTest additions, and green pipeline verification runs.

### 1. Out-of-the-Box Demo Mode (Insecure Defaults)
For local development and quick-start demonstrations, LoreTest includes functional defaults in `appsettings.json` (such as local database connection strings with standard passwords and a local JWT secret key). Anyone cloning this repository can run `dotnet run` or `docker compose up` and it will work instantly with zero configuration.

### 2. Production Security (Strict Overrides)
> [!WARNING]
> **Never use the default database passwords or JWT secret keys committed in the repository in public-facing or production environments.**

For real-world and production deployments, the insecure defaults in `appsettings.json` **MUST** be overridden by injecting secure credentials via **Environment Variables**. ASP.NET Core automatically parses and prioritizes these environment overrides at startup:

| Configuration Path | Environment Variable Override | Purpose |
| :--- | :--- | :--- |
| `ConnectionStrings:DefaultConnection` | `ConnectionStrings__DefaultConnection` | Secure connection string to production PostgreSQL |
| `Jwt:Secret` | `Jwt__Secret` | Cryptographically secure 256-bit JWT signing key |

#### Local Development Secrets (Optional)
If you wish to secure your secrets locally during active development without committing them to the workspace, you can initialize and set them using the .NET `user-secrets` CLI:
```powershell
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Password=YourSecurePassword;..."
dotnet user-secrets set "Jwt:Secret" "YourProductionSecureJWTKeyAtLeast32Chars!"
```

---

## 🛠 Features
- **Dashboard & Analytics**: Track active test runs, weekly progress, and real-time execution statistics.
- **Jira Integration**: Automatically create bugs and link them directly to Jira tickets.
- **Configurable Legal Documents**: Built-in Privacy Policy and Terms & Conditions with admin management, database persistence, and highlighted placeholders for self-hosted instances.
- **Audit Logging**: Full EF Core change traceability and audit trails for all sensitive operations.
- **Multi-language Support**: Dynamic localization for global teams.
- **Accessibility**: WCAG 2.2 AA compliant contrast, semantics, and keyboard navigation.
- **Observability Stack**: Prometheus metrics and Grafana dashboards via container stats export.
- **Modern CI/CD Pipeline**: GitHub Actions running on Node.js 24 runtime, automated testing, container deployment, Playwright end-to-end suites, and GitHub Pages Allure reporting.

## 📄 License
Licensed under the [MIT License](LICENSE.txt).

