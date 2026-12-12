# ULB Transfer — Windows

Version Windows de l'app macOS **ULB Transfer** (`/Users/choukrimazid/Dev/ULB-Transfer-macOS`, repo `fibre81/ULB-Transfer-macOS`) :
client **SFTP / FTP / FTPS / WebDAV(S)** en **double panneau**, avec la même sécurité que la version macOS.

Stack : **WinUI 3** (`net10.0-windows10.0.19041`), **Windows App SDK 1.8** self-contained, unpackaged (`WindowsPackageType=None`),
**Core** en `net10.0` testable cross-platform. Même pattern de projet que `Pdf-ULB-Windows`.

## Structure

```
ULBTransfer.sln
src/
  ULBTransfer.Core/          bibliothèque net10.0 (testable partout)
    Models/                  ConnectionProfile, FileItem, PaneEndpoint, AppPreferences, RemotePathHelper, TransferTask…
    Services/
      IFileBackend.cs        contrat des backends
      SftpBackend.cs         SSH.NET (auth mot de passe en mémoire, clé privée, proxy SOCKS5/HTTP, throttle)
      FtpBackend.cs          FluentFTP (FTPS explicite/implicite, fail-closed si proxy activé, rate limit, XSHA1/XCRC, MFMT)
      WebDavBackend.cs       HttpClient PROPFIND/MKCOL/MOVE/GET/PUT + redirect policy (strip Authorization cross-origin)
      LocalFileBackend.cs    opérations locales, copie atomique, corbeille
      TransferManager.cs     file d'attente, reprise, conflits, vérification SHA-256, dates préservées
      ConnectionManager.cs   connexions actives, reconnexion auto (backoff), mots de passe DPAPI
      SecurityValidator.cs   validation host/username/port, anti-injection CRLF, noms de fichiers sûrs
      PathSafety.cs          anti path-traversal, comparaison de fichiers
      CredentialStore.cs     DPAPI (équivalent Windows du Keychain macOS)
      Quarantine.cs          Mark-of-the-Web (NTFS Zone.Identifier, équivalent de com.apple.quarantine)
      HostKeyStore.cs        known_hosts (plain + hashé HMAC-SHA1), vérification clé d'hôte SSH (TOFU + mismatch)
      ArchiveService.cs      ZIP/tar.gz, anti-ZipSlip (.., chemins absolus, symlinks), garde TOCTOU
      FolderSyncService.cs  synchro de dossiers récursive (miroir/update/bidirectionnel)
      MultiRenameEngine.cs, RecursiveSearchService.cs, GitService.cs, FileDiffService.cs,
      ChecksumService.cs, RemoteEditManager.cs, ActivityLogStore.cs, PreferencesStore.cs
  ULBTransfer/               app WinUI 3 (Views/, ViewModels/, Strings/fr|en, Assets/)
tests/ULBTransfer.Core.Tests/  xUnit net10.0 (sécurité, parsers, transferts, archives…)
```

## Build (sur une machine Windows)

Prérequis : [.NET SDK 10](https://dotnet.microsoft.com/download) + composants Windows App SDK (via Visual Studio 2022
« Développement Desktop .NET » ou `winget install Microsoft.WindowsAppSDK` pour le runtime).

```powershell
dotnet restore src/ULBTransfer/ULBTransfer.csproj
dotnet build src/ULBTransfer/ULBTransfer.csproj -c Release -p:Platform=x64
# binaire : src/ULBTransfer/bin/x64/Release/net10.0-windows10.0.19041.0/win-x64/ULBTransfer.exe (self-contained)
```

Tests (Core, cross-platform — tournent aussi sur Linux/macOS avec le SDK .NET 10) :

```powershell
dotnet test tests/ULBTransfer.Core.Tests/ULBTransfer.Core.Tests.csproj -c Release
```

CI : `.github/workflows/ci.yml` — build complet + tests sur `windows-latest`, tests Core sur `ubuntu-latest`.

## Sécurité (parité avec la version macOS)

| Risque | macOS | Windows |
|---|---|---|
| Stockage mots de passe | Keychain | **DPAPI** (`ProtectedData`, CurrentUser) dans `%AppData%\ULB Transfer\secrets` (ACL user-only) |
| Mot de passe SFTP exposé | non (fichier 0600 dans dir 0700) | non (SSH.NET en mémoire, jamais d'env/process) |
| Fichier téléchargé exécuté | `com.apple.quarantine` | **Mark-of-the-Web** (`Zone.Identifier` ADS, ZoneId=3) |
| Clé d'hôte SSH | `known_hosts` + empreinte + alerte MITM | `~/.ssh/known_hosts` (plain + hashé), `SHA256:` fingerprint, challenge UI |
| Redirect qui vole les credentials | strip `Authorization` si host/scheme/port changent | idem (`WebDavRedirectPolicy` + handler) |
| TLS | min TLS 1.2, vérification certificats, option « TLS non sécurisé » avertie | idem (SocketsHttpHandler, FluentFTP `ValidateAnyCertificate`) |
| Injection commandes FTP | CRLF bloqué | idem (`SecurityValidator.ValidateFtpCommandArgument`) |
| ZipSlip | scan entrées + TOCTOU | idem (`ArchiveService.IsZipSlipUnsafe` + check size/mtime) |
| Path traversal local | `PathSafety` | idem (FullPath canonique, OrdinalIgnoreCase) |
| Fichiers de config | 0600 | ACL user-only (`%AppData%\ULB Transfer`) |
| Logs | redaction secrets, rotation 5 Mo | idem (`ActivityLogStore`) |
| Verrouillage app | Touch ID (option) | **Windows Hello** (`UserConsentVerifier`, option) |

## Fonctionnalités (parité macOS)

Double panneau + onglets, favoris (serveurs + dossiers locaux), import FileZilla XML / export-import JSON,
transferts avec file d'attente (pause/reprise/annulation, 1–8 simultanés), conflits (écraser/ignorer/si plus récent/conserver les deux),
reprise de transfert, préservation des dates, vérification d'intégrité SHA-256 optionnelle, connexion auto,
archives ZIP/tar.gz (création + extraction sécurisée), recherche récursive, renommage par lot (regex),
diff de fichiers texte, checksums, panneau Git local, synchro de dossiers, édition distante (auto-upload),
aperçu texte/image, montage SMB/AFP/NFS, terminal SSH, proxy HTTP/SOCKS5, préférences, logs persistants,
localisation **FR/EN**, version affichée dans les préférences (À propos).

## Roadmap packaging

L'app est **unpackaged** (accès disque complet, comme le `.app` macOS). Pour la distribution :
1. Signature **Authenticode** du `.exe` (certificat code signing).
2. Mise à jour auto : packager en **MSIX** (WindowsPackageType=MSIX) ou intégrer un updater (Squirrel/WinSparkle).
3. Optionnel : Microsoft Store.
