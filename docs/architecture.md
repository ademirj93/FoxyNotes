# FoxyNotes — Arquitetura e Decisões Técnicas

## Visão Geral
O **FoxyNotes** é um aplicativo multiplataforma de notas e organização pessoal construído em **.NET 10 LTS**, **C#** e **Avalonia UI 12.2.2**, seguindo Clean Architecture, SOLID e desenvolvimento incremental.

## Estrutura da Solução (Fases 1–8)
- `src/FoxyNotes.Domain`: Entidades, modelo estruturado de blocos (`NoteDocument`), regras de negócio e contratos de sincronização/hash sem dependências externas.
- `src/FoxyNotes.Application`: Casos de uso, DTOs, interfaces de repositório/infraestrutura e validações.
- `src/FoxyNotes.Infrastructure`: Persistência local SQLite via Entity Framework Core (`WAL`, `PRAGMA foreign_keys=ON`, FTS5), caminhos de dados por SO, hash SHA-256 e armazenamento seguro de credenciais.
- `src/FoxyNotes.UI`: Camada visual compartilhada em Avalonia (Views, ViewModels MVVM com `CommunityToolkit.Mvvm`, design system com tema Claro/Escuro/Sistema, assets locais).
- `src/FoxyNotes.Desktop`: Ponto de entrada para Windows 10/11 e Linux (AppImage).
- `src/FoxyNotes.Sync` *(Fase 6)*: Motor de sincronização bidirecional, fila `Outbox`, detecção de conflitos e mesclagem aditiva não destrutiva.
- `src/FoxyNotes.CloudProviders` *(Fase 5)*: Integrações OAuth 2.0 PKCE com Google Drive, Dropbox e Microsoft OneDrive.
- `src/FoxyNotes.Android` *(Fase 8 / Mobile)*: Ponto de entrada Android (`AvaloniaAndroidApplication<TApp>`) com adaptações móveis.
- `tests/FoxyNotes.UnitTests` & `tests/FoxyNotes.IntegrationTests`: Testes automatizados de domínio, casos de uso, SQLite real e sincronização.

## Decisões Arquiteturais
1. **Modelo de Documento Estruturado em Blocos (`NoteDocument`):**
   - Evita dependência comercial (`Avalonia.Controls.RichTextEditor` / Avalonia Pro) e perdas de formatação de conversões Markdown/HTML puras.
   - Garante round-trip determinístico em JSON entre Windows, Linux e Android, suporte nativo a checklists interativos e separação limpa de binários (anexos referenciados apenas por `AttachmentId` UUID).
2. **Identificadores Globais e Exclusão Lógica:**
   - Todas as entidades sincronizáveis utilizam `Guid` (`Guid.CreateVersion7()`), `CreatedAt`, `UpdatedAt`, `DeletedAt` (tombstone), `Version`, `LastSyncedVersion`, `ContentHash` e `SyncStatus`.
3. **Separação Estrita de Binários e Dados:**
   - Dados do usuário nunca são armazenados junto ao diretório de instalação/AppImage (`%LocalAppData%\FoxyNotes` no Windows, `$XDG_DATA_HOME/FoxyNotes` no Linux, `LocalApplicationData` no Android).

## Execução e Testes (Ambiente Local)
Quando `dotnet` no `PATH` apontar apenas para runtimes, utilize o SDK 10 instalado em `%USERPROFILE%\.dotnet\dotnet.exe`:
```powershell
& "$env:USERPROFILE\.dotnet\dotnet.exe" restore
& "$env:USERPROFILE\.dotnet\dotnet.exe" build
& "$env:USERPROFILE\.dotnet\dotnet.exe" test
& "$env:USERPROFILE\.dotnet\dotnet.exe" run --project src/FoxyNotes.Desktop/FoxyNotes.Desktop.csproj
```
