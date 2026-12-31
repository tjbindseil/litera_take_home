# C# port

A C# / .NET 10 port of the TypeScript workflow in the parent directory. Same rules, JSON and demo; see the [main README](../README.md) for the design.

Requires the .NET 10 SDK. Run from this directory:

```sh
dotnet run --project src/RegulatedWorkflow            # demo; set TRACE=1 to print each step
dotnet test
```

Without the SDK, use Docker:

```sh
docker run --rm -v "$PWD":/w -w /w mcr.microsoft.com/dotnet/sdk:10.0 dotnet test --artifacts-path /tmp/artifacts
```

## Where it differs from the TypeScript

- **Validation:** `Validation.cs` replaces Zod. It is written by hand because `System.Text.Json`'s enum converter also accepts numbers and other casings.
- **Concurrency:** .NET runs requests on several threads, so `ApprovalStore` takes a lock to check and consume an approval in one step. The audit sink is locked too.
- **Audit labels:** `AuditLabel` has a private constructor, so free text cannot be passed as an action or status.
