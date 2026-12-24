# gRPC Probe (AOT)

Small Native AOT-capable console tool to call the local extension server for test purposes.

## Commands

- `ping`: verifies server availability.
- `get-type-files`: calls `GetTypeFiles` and prints summary information.
- `create-or-update`: calls `CreateOrUpdate` for a resource.
- `get`: calls `Get` for a resource.

## How it connects

The extension host only accepts mutual TLS connections from the process that launched it: the certificates are sent
through its standard input. The probe therefore starts the extension given by `--extension`, runs one command, then stops it.
It cannot connect to a host that is already running.

## Run

Build the solution first, then:

```powershell
dotnet run --project "BicepLocalExtension.GrpcProbe/BicepLocalExtension.GrpcProbe.csproj" -- --command ping --extension .\BicepLocalExtension\bin\Debug\net11.0\win-x64\BicepLocalExtension.exe
dotnet run --project "BicepLocalExtension.GrpcProbe/BicepLocalExtension.GrpcProbe.csproj" -- --command get-type-files --extension .\BicepLocalExtension\bin\Debug\net11.0\win-x64\BicepLocalExtension.exe --output .\type-files
dotnet run --project "BicepLocalExtension.GrpcProbe/BicepLocalExtension.GrpcProbe.csproj" -- --command create-or-update --extension .\BicepLocalExtension\bin\Debug\net11.0\win-x64\BicepLocalExtension.exe --type MyResource --properties-file .\my-resource.properties.json
dotnet run --project "BicepLocalExtension.GrpcProbe/BicepLocalExtension.GrpcProbe.csproj" -- --command get --extension .\BicepLocalExtension\bin\Debug\net11.0\win-x64\BicepLocalExtension.exe --type MyResource --identifiers-file .\my-resource.identifiers.json
```

## Publish AOT

```powershell
dotnet publish "BicepLocalExtension.GrpcProbe/BicepLocalExtension.GrpcProbe.csproj" -c Release -r win-x64
```
