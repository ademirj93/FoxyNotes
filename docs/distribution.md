# Guia de Empacotamento e Distribuição — FoxyNotes

Este documento descreve como gerar os pacotes de distribuição do **FoxyNotes** para Windows, Linux e Android preservando integralmente os dados locais dos usuários durante instalações e atualizações.

---

## Princípios de Separação e Segurança

- **Binários vs. Dados do Usuário**:
  - Windows: executável/instalador fica em `%ProgramFiles%\FoxyNotes` ou `%LOCALAPPDATA%\Programs\FoxyNotes`; banco SQLite, anexos, backups e credenciais protegidas via DPAPI ficam exclusivamente em `%LOCALAPPDATA%\FoxyNotes`.
  - Linux: o AppImage é somente leitura e montado em `/tmp/.mount_*`; os dados do usuário ficam em `$XDG_DATA_HOME/FoxyNotes` (`~/.local/share/FoxyNotes`).
  - Android: os dados ficam em `ApplicationData` privado do app (`com.foxynotes.app`), nunca expostos em armazenamento externo público sem consentimento.
- Nenhum instalador, pacote ou atualizador remove ou sobrescreve os dados do usuário.

---

## 1. Windows (Executável Self-Contained + Instalador Inno Setup)

### Pré-requisitos de build
- .NET 10 SDK (`10.0+`).
- (Opcional) Inno Setup 7+ (ou 6) para empacotar o instalador `.exe`.
- (Opcional) `signtool.exe` + variável `FOXYNOTES_CERT_THUMBPRINT` para assinatura Authenticode.

### Execução
```powershell
.\packaging\windows\build-windows.ps1 -RuntimeIdentifier win-x64 -Version 1.0.0 -SingleFile
```
Gera em `artifacts\windows\win-x64\dist\`:
- Instalador `FoxyNotes-Setup-<versão>-win-x64.exe` (ou executável portátil self-contained caso o Inno Setup não esteja instalado).
- Arquivo `.sha256` e `manifest.json` pronto para o servidor de atualizações.

---

## 2. Linux (AppImage x86_64 / aarch64)

### Pré-requisitos de build (em host Linux)
- .NET 10 SDK.
- `appimagetool` instalado no `PATH`.

### Execução
```bash
chmod +x packaging/linux/build-appimage.sh packaging/linux/AppRun
./packaging/linux/build-appimage.sh linux-x64 1.0.0 https://updates.seu-dominio.com
```
Gera `artifacts/linux/linux-x64/dist/FoxyNotes-<versão>-x86_64.AppImage`, `.sha256` e `manifest.json`.
Durante auto-atualizações em Linux, o cliente substitui atomicamente `$APPIMAGE` usando backup `.bak` e rollback automático em caso de falha.

---

## 3. Android (APK assinado e AAB Google Play)

O projeto móvel encontra-se em `src/FoxyNotes.Android/` com interface dedicada (`MobileShellView` com navegação inferior, botão flutuante `+`, editor adaptado ao teclado virtual, seletor nativo de galeria/arquivos, compartilhamento `ACTION_SEND` e sincronização via `JobScheduler` respeitando rede e bateria).

### Pré-requisitos de build
```bash
dotnet workload install android
```

### Variáveis de ambiente para assinatura de produção
Defina em ambiente seguro (CI/CD ou cofre local, nunca no código):
- `FOXYNOTES_ANDROID_KEYSTORE`
- `FOXYNOTES_ANDROID_KEY_ALIAS`
- `FOXYNOTES_ANDROID_KEY_PASS`
- `FOXYNOTES_ANDROID_STORE_PASS`

### Execução
```powershell
.\packaging\android\build-android.ps1 -Version 1.0.0 -VersionCode 1 -GeneratePlayStoreAab
```

---

## 4. Servidor de Atualizações

Para gerar e testar o feed `manifest.json` localmente:
```bash
dotnet run --project tools/FoxyNotes.UpdateServer -- generate --dir artifacts/windows/win-x64/dist --version 1.0.0 --base-url https://updates.seu-dominio.com
dotnet run --project tools/FoxyNotes.UpdateServer -- serve --dir artifacts/windows/win-x64/dist --port 8787
```
