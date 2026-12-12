# Code signing policy

InfoAzi maintains Service Desk. Beppe Del Sole is the project maintainer and designated release approver. Pull requests from outside the team require review before merging. Maintainers must enable multi-factor authentication for repository and signing access.

The signing process is designed to start from a GitHub Actions build for a reviewed commit. Production signing requires approval of the release by its approver. When signing is available, the MSI and its shipped Service Desk executables must match the release version, the Windows signatures and timestamps must verify, and the package served over HTTPS must match the hash in the authenticated update manifest.

The project is preparing to apply for SignPath Foundation signing. The unsigned builds currently published by the build workflow carry no Authenticode signature. The official automatic update manifest is generated and signed separately from the public build. The private key used for that manifest is held by InfoAzi and is not included in the repository.

## Privacy and network access

The desktop application contacts InfoAzi to check and retrieve updates. Features may contact Windows Update, WinGet and hardware vendors to download updates, the user's selected network or FTP backup destination, or Tailscale when requested. Optional Ollama suggestions contact the local service at `127.0.0.1`. See the [product documentation](https://www.infoazi.net/service-desk.html) for the available controls and the [InfoAzi website privacy policy](https://www.infoazi.net/privacy.html) for website data processing.
