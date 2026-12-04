# winget source

Houston is installed and updated with winget from the same self-hosted source as
[EdgeLink](https://github.com/xelossan/EdgeLink); the server and its setup are described in
[EdgeLink's deploy/winget-source](https://github.com/xelossan/EdgeLink/tree/master/deploy/winget-source).
Nothing but manifests is hosted there; the installer is downloaded from Houston's GitHub releases.

How a release reaches winget:

1. A `v*` tag makes the release workflow run `New-Manifest.ps1` and attach `xelossan.Houston.yaml`
   to the GitHub release.
2. On the server, `rewinged-sync` copies the manifests of new releases of the repositories in its
   `PACKAGES` list, this one among them, into the directory rewinged serves.

## Client

With the source added once (see EdgeLink's instructions), in any terminal:

```powershell
winget install xelossan.Houston -s <source name>
winget upgrade xelossan.Houston
```

The package is the machine-wide installer (`installer/Houston.iss`): Windows asks for administrator
rights. It needs the .NET 10 Desktop Runtime (`winget install Microsoft.DotNet.DesktopRuntime.10`).
An upgrade stops a running Houston and starts it again afterwards; the Apollo instances keep running
meanwhile.
