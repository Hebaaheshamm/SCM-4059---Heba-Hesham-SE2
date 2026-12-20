# Postman demo

1. Start Docker Desktop. From the repository root, run this single command. It builds and starts both services, runs the integration checks, then prints short lived user and administrator tokens:

   ```powershell
   .\scripts\start-demo.ps1
   ```

2. In Postman, import `SCM-4059.postman_collection.json` and `SCM-4059-local.postman_environment.json`. Select the `SCM-4059 Local` environment and paste the printed values into `userToken` and `adminToken`. Keep these generated tokens out of Git.
3. Send requests 1 through 8 in order. Request 3 stores the created transaction ID in the active environment. Expected results: health `200`, create `201` with `credits: 6`, invalid rental days `400`, user update `403`, admin update `200`, cancel `204`.
4. SOAP availability is request 10. The WSDL is available with `GET http://localhost:5001/soap/availability?wsdl`.
5. For gRPC, create a Postman gRPC request for `localhost:5002`, import `../src/Contracts/availability.proto` as the service definition, then invoke `Availability/GetAvailability` with `{"resourceId":"4059-R1"}`.
6. For WebSocket, create a Postman WebSocket request for `ws://localhost:5001/ws`. Add `Authorization: Bearer <user token>` in Headers, connect, then send `{"action":"subscribe","resourceId":"4059-R1"}`. Send another rental POST from the collection to see the created event.
7. Request 9 resets demo state and initial capacities. Finish with `docker compose down` when the demo is over.
8. The assignment also requires a live code/config change. Before ending the demo, edit `assignment-config.json` and change `businessRule.maximumRentalDays` from `4` to `3`. Run `docker compose up --build -d`, then send a valid rental POST with `rentalDays: 4`; it should now return `400`. Restore the value to `4` and run `docker compose up --build -d` again after the demo.

The collection and environment contain no real token or signing key. Tokens are generated locally for each demo session.

This command works in Windows PowerShell 5.1. If PowerShell blocks the local script, run `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\start-demo.ps1` from the repository root.
