# Local Hermes deployment and verification

The optional Compose overlay adds a single Hermes gateway and a CPU llama.cpp server to the release stack. Use a dedicated tenant and synthetic data for the pilot. The tested configuration used Docker Desktop with about 13.5 GiB for Linux containers and a local Qwen3.5 4B UD-Q4_K_XL GGUF. The model file, passwords and certificates are not bundled. This is a single-host setup, not a replicated deployment.

## Start a pilot

1. From the repository root, copy docker/.env.example to docker/.env for a fresh installation. Keep existing deployments and their secrets separate. Use distinct random secrets for PostgreSQL, the OAuth client and the signing PFX. Supply a long-lived RSA signing and encryption PFX and its password. Configure the initial admin email and password. Use HTTP_USEHTTPS=false only for a loopback-only pilot. The release stack binds port 8080 on localhost. Use TLS before granting network access.
2. Start the base stack. The first launch migrates PostgreSQL and creates the initial tenant. Use a dedicated Compose project name so an existing stack is never selected accidentally.

```powershell
$base = @('compose','-p','tuesday-pilot','--env-file','docker/.env','-f','docker/compose.release.yaml')
docker @base up -d --build --wait
docker @base exec -T postgres psql -U tuesday -d tuesday -c 'SELECT "Id", "Slug" FROM tenants;'
```

Use your configured database and user if different. Verify the administrator can sign in. Clear BOOTSTRAP_ADMIN_EMAIL and BOOTSTRAP_ADMIN_PASSWORD after setup. Add these entries to the ignored docker/.env file.

```dotenv
HERMES_TENANT_ID=<selected tenant UUID>
HERMES_API_KEY=<unique random secret of at least 32 bytes>
HERMES_GGUF=<absolute file path to the GGUF, using forward slashes>
```

3. Enable the local expert services. Keep using both files for future upgrades and restarts. The first model load may take several minutes.

```powershell
$stack = $base + @('-f','docker/compose.hermes.yaml')
docker @stack config -q
docker @stack up -d --wait --wait-timeout 300
docker @stack ps
Invoke-RestMethod http://127.0.0.1:8080/health/ready
```

4. Check all five services. The readiness endpoint covers PostgreSQL, Redis and storage. The model and Hermes have separate checks. Sign in at http://127.0.0.1:8080/experts and generate a short fictional brief. Verify Review, reload the page, then publish to a dedicated internal board. Check for one new item and one update. Test a second brief scheduled in UTC. The scheduler checks every 30 seconds. Stop the pilot with `docker @stack down` to retain its named database and storage volumes.

## Boundaries

Hermes v0.23.0 listens on the app network namespace's loopback. Only the internal inference network exposes the model. The 65,536-token window meets this Hermes version's minimum. The configured profile disables toolsets, memory and user profiling. Tuesday queries /v1/toolsets before sending each brief and rejects enabled or malformed tool entries. An external gateway must support that endpoint alongside /v1/chat/completions. The check relies on honest gateway reporting and does not replace isolation.

The app and Hermes share networking. Hermes can reach services accessible to the app. Operators with Docker access can see container environment variables. Review profile storage, gateway logs, session retention, egress restrictions, backup and restore, and secret management before processing real customer information. Do not reuse one profile for unrelated tenants. The deployment test used a disposable signing certificate and loopback HTTP. Public ingress and partner access from outside the host were not tested.

## Reproduce tests

Run `./scripts/test-portal.ps1` from PowerShell with Docker and .NET 10 available. It creates disposable PostgreSQL and Redis instances with random loopback ports, runs the solution tests and stops the temporary containers. The HTTP tests use a simulated Hermes handler. The browser pilot above separately verifies live inference.

In the local verification, all 166 tests passed. Real requests reached all three specialists, including a scheduled sales draft. The stored campaign draft survived a database restart. One readiness probe failed on the old connection before the next probe recovered. Approval created one board item and one update. These checks cover functionality, not production capacity or model quality.
