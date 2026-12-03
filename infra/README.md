# Deploy LedgerCore to Azure

The container includes the API and built web client. The deployment workflow builds an immutable image in Azure Container Registry, migrates PostgreSQL in an Azure Container Apps Job, and deploys the same image digest to Azure Container Apps after the migration succeeds. [Microsoft Learn · Container Apps deployment](https://learn.microsoft.com/en-us/azure/developer/azure-developer-cli/container-apps-workflows)

## Prerequisites

- An Azure resource group with a Container Apps environment, an ACR registry, and a user-assigned managed identity with registry pull access. Use an environment connected to the PostgreSQL Flexible Server over private networking and DNS.
- A dedicated PostgreSQL database in the `public` schema, an object-owning migration credential, and a separate login named `ledger_runtime`. Use TLS with certificate and hostname verification, for example `SSL Mode=VerifyFull` with the appropriate trusted root configuration.
- A GitHub Actions federated Entra identity with rights to submit ACR builds, resolve image digests, deploy into the resource group, and assign the existing pull identity to app and job resources.
- An HTTPS OIDC provider with a public SPA client, authorization code with PKCE, a separate API audience, and a delegated access-token scope. Register `https://<app-host>/callback` and the post-logout URL `https://<app-host>/`. Use the provider's stable `sub` claim from **API access tokens** when provisioning users.

## GitHub production environment

| Setting | Purpose |
| --- | --- |
| `AZURE_RESOURCE_GROUP`, `AZURE_CONTAINER_APPS_ENV`, `AZURE_ACR_NAME` | Target Azure resources |
| `AZURE_ACR_PULL_IDENTITY_ID`, `AZURE_CONTAINER_APP_NAME` | Full managed identity resource ID and app name |
| `OIDC_AUTHORITY`, `OIDC_AUDIENCE`, `OIDC_CLIENT_ID` | HTTPS issuer, JWT audience, and browser client ID |
| `OIDC_SCOPE`, `OIDC_REQUIRED_SCOPE` | Requested OIDC scope string and the exact scope claim value the API requires |
| `OIDC_BOOTSTRAP_SUBJECT` | API token subject for the first administrator |
| `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` | GitHub environment secrets for Azure federated login |
| `LEDGER_MIGRATION_CONNECTION`, `LEDGER_RUNTIME_CONNECTION` | GitHub environment secrets for the PostgreSQL connection strings |

For the first deployment, run the migration image once as a Container Apps Job with the migration connection and `--migrate`. Run [runtime-grants.sql](runtime-grants.sql) as the migration owner once the tables exist. This gives the application role scoped write access and leaves account balance projection to the journal trigger. Revisit grants when future migrations introduce tables or write paths. The first migration also opens the settlement clearing account and provisions the administrator when a bootstrap subject is supplied.

Run **Deploy to Azure** from GitHub Actions. The deployment summary records the URL after the container becomes ready. Register the actual hostname with your OIDC provider, then verify sign-in and provisioning with your own test tenant. The Azure templates use existing infrastructure so that database networking, credentials, and identity ownership stay under your subscription's control. [Microsoft Learn · Container Apps networking](https://learn.microsoft.com/en-us/azure/container-apps/networking)
