# SCM-4059: Equipment Rental and Rental Credits

Individual Software Configuration Management assignment for student ID ending in **8**.

| Assignment field | Value |
| --- | --- |
| Assignment number | 4059 (last four ID digits 4058 + 1) |
| Assigned project | Equipment: Rental / Rental credits |
| Initial resources | 4059-R1 = 4079, 4059-R2 = 4084, 4059-R3 = 4089 credits |
| Business rule | A rental uses `quantity × rentalDays` credits; rental days are 1–4 |
| Kubernetes namespace | `scm-4059` |
| Local images | `scm-4059-rental:1.0.0`, `scm-4059-availability:1.0.0` |

## Services and communication

```mermaid
flowchart LR
  Client[REST / WebSocket client] -->|HTTP/1.1 + signed JWT| A[Service A: Rental]
  A -->|gRPC over HTTP/2, internal| B[Service B: Availability]
  Soap[SOAP 1.1 client, local/internal] --> A
  A -->|reservation, adjustment, release| B
  A -->|WebSocket event| Client
```

Service A owns rental transactions and exposes REST, SOAP availability reads, and a persistent WebSocket endpoint. Service B owns the three rental-credit pools and exposes the typed gRPC contract at [availability.proto](src/Contracts/availability.proto). Both services load the personalised seed data from [assignment-config.json](assignment-config.json). Storage is in memory; each service runs one replica and starts from the initial seed after restart. `POST /api/admin/reset` restores both stores and is admin-only.

## Dependencies

- .NET SDK / ASP.NET Core 10.0 (the provided host has SDK 10.0.400).
- `Grpc.AspNetCore`, `Grpc.Net.ClientFactory`, `Grpc.Net.Client`, `Grpc.Core.Api`, and `Grpc.Tools` 2.85.0; `Google.Protobuf` 3.34.0.
- `CoreWCF.Http` and `CoreWCF.Primitives` 1.9.2 for SOAP 1.1 and WSDL.
- `Microsoft.AspNetCore.Authentication.JwtBearer` and `Microsoft.AspNetCore.OpenApi` 10.0.16. `Microsoft.Bcl.Cryptography` is pinned to the patched 10.0.16 transitive dependency.
- Docker Desktop with Compose and a local Kubernetes cluster/context (`kubectl`). The local automated deployment script also supports `kind` when its CLI/context is installed.

## Build and local tests

From Windows PowerShell 5.1 or PowerShell 7 at the repository root:

```powershell
dotnet build .\SCM-4059.slnx --configuration Release
.\scripts\test.ps1
```

The integration script builds the solution, starts both local services, generates an ephemeral runtime JWT key if none is supplied, and runs the console client. It covers REST create/read/update/cancel, business-rule validation, insufficient credits and unchanged state, downstream gRPC failure and unchanged transaction state, SOAP response/WSDL/fault, WebSocket acknowledgement/error/created/updated/cancelled events on one connection, JWT signature/expiry/issuer/audience rejection, missing tokens, and 403 role checks. The labelled run output and service logs are written under `evidence/logs/`. The script stops its local service processes when it exits.

To run a service manually, set `Jwt__SigningKey` to a runtime-only value of at least 32 UTF-8 bytes, set `Jwt__Issuer=scm-4059.local` and `Jwt__Audience=scm-4059-rental-api`, start Availability.Service on port 5002, then Rental.Service on port 5001 with `Availability__Address=http://localhost:5002`. Do not place a key in a tracked file.

Generate a demo token at runtime:

```powershell
$env:Jwt__SigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
$env:Jwt__Issuer = 'scm-4059.local'
$env:Jwt__Audience = 'scm-4059-rental-api'
$adminToken = (& .\scripts\issue-token.ps1 -Role admin -Subject demo-admin).Trim()
$userToken = (& .\scripts\issue-token.ps1 -Role user -Subject demo-user).Trim()
```

The tokens are signed using HS256. Service A validates signature, expiry, issuer, and audience. Creation/read require a valid token; only `admin` role tokens can update, cancel, or reset. The scripts never write the signing key or generated tokens to repository files.

## REST, OpenAPI, SOAP, and WebSocket

- Base URL: `http://localhost:5001`; OpenAPI JSON: `/openapi/v1.json`; included request/response examples: [docs/openapi.yaml](docs/openapi.yaml).
- Interactive Swagger UI: `http://localhost:5001/swagger`. Use the **Authorize** button with a demo JWT from `scripts/start-demo.ps1` to try protected REST requests; omit the `Bearer ` prefix when pasting the token.
- REST resource: `/api/transactions`; JSON requests require `resourceId`, `equipmentName`, `renter`, `quantity`, and `rentalDays`.
- WebSocket: `ws://localhost:5001/ws`. Connect with `Authorization: Bearer <JWT>` and send `{"action":"subscribe","resourceId":"4059-R1"}`. Events contain `transactionId`, `resourceId`, `eventType`, and `remainingCapacity`.
- SOAP endpoint: `/soap/availability`; WSDL: `/soap/availability?wsdl`. SOAP messages are unauthenticated inside the private service boundary. Example request bodies are in [soap](soap/).
- gRPC listens on port 5002 locally and port 8080 inside the private Docker/Kubernetes network. Its five RPC methods are described by the proto contract.

The executable console test client demonstrates the REST transaction, SOAP availability response and fault, and WebSocket notifications. The service-level SOAP operation reads live capacity through Service B's gRPC client rather than a duplicate copy of the seed data.

## Postman demonstration

The guided REST and SOAP Postman collection, environment template, and step-by-step protocol notes are in [postman](postman/). Start Docker Desktop and run `.\scripts\start-demo.ps1` from Windows PowerShell at the repository root to build/start both services, run the integration checks, and generate short lived demo JWTs. The script stores the runtime signing key in the ignored local `.env` file; do not commit that file or paste generated tokens into a shared Postman workspace.

## Docker

Docker Desktop must be running. The Compose ports bind to loopback only; SOAP and gRPC are for isolated local development.

```powershell
$env:JWT_SIGNING_KEY = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
docker compose build
docker compose up -d
docker compose ps
docker compose logs --tail 50
docker compose down
```

The two Dockerfiles publish versioned .NET 10 service images. Compose routes Service A to `http://availability:8080` over its private network and exposes local ports 5001/5002 only on `127.0.0.1` for testing.

## Kubernetes and local pipeline

The Deployment and ClusterIP Service manifests are in [deploy/k8s](deploy/k8s/). The deployment script creates the runtime Secret from the current shell environment; [secret.template.yaml](deploy/k8s/secret.template.yaml) contains a placeholder and must not receive a real key. Create/enable a local cluster first, then run:

```powershell
$env:JWT_SIGNING_KEY = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
.\scripts\build-deploy.ps1
```

The script requires a Git commit, runs the complete local test stage first, stops on any failure, builds commit-tagged images, loads them into a `kind` cluster when applicable, applies the namespace and Secret, deploys both services, and waits for rollout. It writes a labelled pipeline log under `evidence/logs/`.

The local Kubernetes API checks use loopback port-forwards and save a second labelled log:

```powershell
.\scripts\test-k8s.ps1
```

This script creates a new ephemeral runtime signing key, updates the local Kubernetes Secret, restarts Rental, and then checks REST, gRPC, SOAP, WebSocket, JWT, and role behavior through the port-forwards on 5101/5102. The key is kept in process memory and the Kubernetes Secret; it is not written to a repository file.

For local API testing after deployment, run separate terminals:

```powershell
kubectl -n scm-4059 port-forward svc/rental 5001:8080
kubectl -n scm-4059 port-forward svc/availability 5002:8080
kubectl -n scm-4059 get deployments,pods,services
```

SOAP and gRPC have no public ingress. Demonstrate pod replacement with the commands in [deploy/README.md](deploy/README.md). A deployment reset starts from seed data because both services use the assignment-approved in-memory storage and one replica.

## Individual demonstration checklist

The course requires a live code or configuration change during the individual demonstration. With the local Docker services running, change `businessRule.maximumRentalDays` in `assignment-config.json` from `4` to `3`, save, and run `docker compose up --build -d`. In Postman, send a valid rental request with `rentalDays: 4` and show the `400` validation response. Restore the value to `4` and run `docker compose up --build -d` again after the demonstration. The live individual change and instructor access cannot be recorded as completed here.

## Sources and attribution

No external application source code was copied into this repository. NuGet dependencies are listed above and are pinned in the project files. Technical references used for API setup: [Microsoft ASP.NET Core gRPC](https://learn.microsoft.com/aspnet/core/grpc/aspnetcore), [Microsoft ASP.NET Core OpenAPI](https://learn.microsoft.com/aspnet/core/fundamentals/openapi/aspnetcore-openapi), [CoreWCF project](https://github.com/CoreWCF/CoreWCF), and the package pages for [CoreWCF.Http](https://www.nuget.org/packages/CoreWCF.Http/1.9.2) and [gRPC.AspNetCore](https://www.nuget.org/packages/Grpc.AspNetCore/2.85.0).

## Scope of current evidence

The executed local, Docker, pipeline, rollout, and port-forward test logs are in `evidence/logs/`. Docker and the one-node `kind` cluster were run locally. The cluster remains local-only; its Rental and Availability Services are `ClusterIP` resources with no public ingress.
