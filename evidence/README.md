# Evidence

Run `pwsh ./scripts/test.ps1` to generate labelled build, REST CRUD, rule-boundary, capacity rejection, gRPC failure, SOAP/WSDL, WebSocket and JWT/role test logs under `logs/`.

Container and Kubernetes execution logs must be captured by running `pwsh ./scripts/build-deploy.ps1` on a host with Docker and a configured local Kubernetes context. Those runtime services were unavailable in the environment used to prepare this repository, so no deployment log or screenshot is represented as completed evidence here. For a live demonstration, capture the terminal output of the deployment, rollout and port-forward checks, plus the requested code/config change and its test.
