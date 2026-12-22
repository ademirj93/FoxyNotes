<p align="center">
  <img src="packaging/assets/foxynotes.svg" width="144" alt="FoxyNotes — Mascote Kitsune segurando papiro aberto" />
</p>

<h1 align="center">FoxyNotes</h1>

<p align="center">
  <strong>Aplicativo multiplataforma de notas, cadernos, checklists, anexos e sincronização segura em nuvem.</strong><br />
  Construído com .NET 10 LTS, C#, Avalonia UI 12, Entity Framework Core + SQLite (FTS5) e Clean Architecture.
</p>

---

## Visão Geral

O **FoxyNotes** combina a flexibilidade organizacional do Notion com a agilidade de uso do Evernote, oferecendo funcionamento completo **offline-first** em armazenamento SQLite local e sincronização bidirecional opcional com provedores em nuvem.

### Plataformas Alvo

- **Windows 10 / 11** (`win-x64` / `win-arm64`) — aplicação desktop *self-contained* e instalador Inno Setup.
- **Linux** (`linux-x64` / `linux-arm64`) — distribuição em **AppImage** com dados preservados em `$XDG_DATA_HOME/FoxyNotes`.
- **Android** — experiência mobile dedicada (`MobileShellView`) com navegação inferior, botão flutuante `+`, editor adaptado ao teclado virtual, compartilhamento nativo e sincronização respeitando rede/bateria.

---

## Principais Funcionalidades

- **Editor rico em blocos**: títulos (`H1`/`H2`/`H3`), parágrafos, negrito, itálico, sublinhado, tachado, links seguros, listas ordenadas e não ordenadas, checklists interativos, citações, blocos de código, separadores, imagens e anexos com **salvamento automático**.
- **Organização completa**: múltiplos cadernos personalizáveis (cor, ícone e proteção ao excluir), sistema flexível de tags, favoritos, notas recentes, arquivo e busca global instantânea indexada via **SQLite FTS5**.
- **Biblioteca local de ícones**: mais de 100 ícones **Bootstrap Icons** em SVG embutidos offline + seletor categorizado de emojis.
- **Anexos e imagens validados**: limite de **5 MB**, validação real por assinatura de bytes (*magic bytes*) para `PNG`, `JPG`, `JPEG`, `WEBP`, `PDF`, `TXT`, `DOCX`, `XLSX` e `ZIP`, armazenados separadamente do JSON principal.
- **Portabilidade e backups**: exportação/importação `.zip` validada contra *Zip-Slip* e backup atômico online do SQLite (`BackupDatabase`).
- **Integração com Nuvem (OAuth 2.0 + PKCE)**: **Google Drive** (`FoxyNotes Files`), sem armazenar senhas do usuário e protegendo tokens via armazenamento criptográfico do sistema operacional (DPAPI no Windows / chaveiro seguro).
- **Sincronização Bidirecional e Conflitos**:
  - Identificação global por **UUIDv7**, controle de versão otimista (`ETag`/`rev`), exclusão lógica por *tombstones* (`DeletedAt`) e retentativas com *backoff*.
  - Assistente de migração inicial (**Cenário A** nuvem vazia; **Cenário B** mesclagem aditiva não destrutiva ou substituição com backup prévio obrigatório).
  - Detecção de conflitos simultâneos com comparação visual lado a lado e opções *Manter Local*, *Usar da Nuvem* ou *Salvar Ambas*.
- **Auto-atualização segura**: verificação via servidor de manifestos HTTPS, progresso de download, verificação obrigatória de **SHA-256**, validação Authenticode (Windows), backup preventivo e scripts de atualização por plataforma.

---

## Arquitetura da Solução

```text
FoxyNotes/
├── src/
│   ├── FoxyNotes.Domain/          # Entidades, documentos em bloco (NoteDocument), regras e hashes
│   ├── FoxyNotes.Application/     # Casos de uso, DTOs, serviços e interfaces
│   ├── FoxyNotes.Infrastructure/  # EF Core + SQLite (FTS5), DPAPI, anexos, backups e atualizações
│   ├── FoxyNotes.CloudProviders/  # Google Drive (OAuth 2.0 + PKCE)
│   ├── FoxyNotes.Sync/            # Motor bidirecional de sincronização, migração e conflitos
│   ├── FoxyNotes.UI/              # Interface Avalonia UI 12 (Desktop + MobileShellView + Temas + SVG)
│   ├── FoxyNotes.Desktop/         # Host executável Desktop (Windows / Linux)
│   └── FoxyNotes.Android/         # Projeto head Android (MainActivity, JobScheduler, Intent Share)
├── tools/
│   └── FoxyNotes.UpdateServer/    # Gerador de manifestos SHA-256 e servidor HTTP de versões
├── packaging/
│   ├── windows/                   # Script Inno Setup (.iss) e pipeline PowerShell
│   ├── linux/                     # AppDir, .desktop, metainfo AppStream e script AppImage
│   ├── android/                   # Scripts de geração de APK assinado e AAB (Google Play)
│   └── assets/                    # Vetor SVG da mascote Kitsune (foxynotes.svg)
├── tests/
│   ├── FoxyNotes.UnitTests/
│   └── FoxyNotes.IntegrationTests/
└── docs/
    ├── architecture.md
    └── distribution.md
```

---

## Como Compilar e Testar

```bash
dotnet restore FoxyNotes.sln
dotnet build FoxyNotes.sln --no-restore
dotnet test FoxyNotes.sln --no-build
```

Para executar a aplicação desktop em desenvolvimento:

```bash
dotnet run --project src/FoxyNotes.Desktop
```

### Configuração de Atualizações (GitHub Releases) e Google Drive

- **URL oficial de atualização**: pré-configurada por padrão para [`https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json`](https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json).
- **Conexão Google Drive (API v3, escopo `https://www.googleapis.com/auth/drive.file`)**:
  - Usa OAuth 2.0 (PKCE + loopback `http://127.0.0.1`) exclusivamente para criar a pasta **`FoxyNotes Files`** e salvar/sincronizar cadernos e anotações, **sem consultar ou armazenar e-mail/perfil ou senha da conta Google**.
  - Para liberar o login em 1 clique (**"Conectar Google"** sem formulários técnicos na UI), inclua suas credenciais Desktop do Google Cloud em `foxynotes.config.json` (veja [foxynotes.config.example.json](foxynotes.config.example.json)), `client_secret.json` na raiz de saída, ou compile passando `-p:FoxyNotesGoogleClientId="..." -p:FoxyNotesGoogleClientSecret="..."`.

Consulte [docs/distribution.md](docs/distribution.md) para instruções de publicação para Windows, Linux AppImage, Android APK/Play Store e servidor de atualizações.
