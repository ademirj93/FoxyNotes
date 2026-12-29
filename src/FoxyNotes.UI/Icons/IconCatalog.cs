using FoxyNotes.Domain.Common;

namespace FoxyNotes.UI.Icons;

public sealed record IconCatalogEntry(
    string Key,
    string Label,
    string Category,
    IconType IconType);

public static class IconCatalog
{
    public static IReadOnlyList<string> BootstrapCategories { get; } =
    [
        "Todas",
        "Notas e Documentos",
        "Organização e Trabalho",
        "Ideias e Tecnologia",
        "Vida e Produtividade"
    ];

    public static IReadOnlyList<string> EmojiCategories { get; } =
    [
        "Todas",
        "Notas e Ideias",
        "Objetos e Trabalho",
        "Expressões",
        "Natureza e Clima",
        "Atividades e Metas",
        "Símbolos"
    ];

    public static IReadOnlyList<IconCatalogEntry> BootstrapIcons { get; } =
    [
        // Notas e Documentos
        new("file-earmark-text", "Nota de texto", "Notas e Documentos", IconType.BootstrapIcon),
        new("file-earmark-richtext", "Documento rico", "Notas e Documentos", IconType.BootstrapIcon),
        new("file-earmark-code", "Nota técnica", "Notas e Documentos", IconType.BootstrapIcon),
        new("journal-text", "Diário de notas", "Notas e Documentos", IconType.BootstrapIcon),
        new("journal-bookmark", "Caderno marcado", "Notas e Documentos", IconType.BootstrapIcon),
        new("journal-check", "Caderno checklist", "Notas e Documentos", IconType.BootstrapIcon),
        new("journal-code", "Caderno código", "Notas e Documentos", IconType.BootstrapIcon),
        new("book", "Livro", "Notas e Documentos", IconType.BootstrapIcon),
        new("bookmark", "Marcador", "Notas e Documentos", IconType.BootstrapIcon),
        new("card-text", "Cartão de nota", "Notas e Documentos", IconType.BootstrapIcon),
        new("sticky", "Post-it", "Notas e Documentos", IconType.BootstrapIcon),
        new("clipboard-check", "Checklist", "Notas e Documentos", IconType.BootstrapIcon),
        new("list-check", "Lista de tarefas", "Notas e Documentos", IconType.BootstrapIcon),
        new("pen", "Caneta", "Notas e Documentos", IconType.BootstrapIcon),
        new("highlighter", "Marca-texto", "Notas e Documentos", IconType.BootstrapIcon),
        new("pencil-square", "Editar", "Notas e Documentos", IconType.BootstrapIcon),

        // Organização e Trabalho
        new("folder", "Pasta", "Organização e Trabalho", IconType.BootstrapIcon),
        new("folder2-open", "Pasta aberta", "Organização e Trabalho", IconType.BootstrapIcon),
        new("collection", "Coleção", "Organização e Trabalho", IconType.BootstrapIcon),
        new("inbox", "Caixa de entrada", "Organização e Trabalho", IconType.BootstrapIcon),
        new("briefcase", "Trabalho", "Organização e Trabalho", IconType.BootstrapIcon),
        new("kanban", "Quadro Kanban", "Organização e Trabalho", IconType.BootstrapIcon),
        new("layers", "Camadas", "Organização e Trabalho", IconType.BootstrapIcon),
        new("diagram-3", "Arquitetura", "Organização e Trabalho", IconType.BootstrapIcon),
        new("tags", "Tags", "Organização e Trabalho", IconType.BootstrapIcon),
        new("tag", "Etiqueta", "Organização e Trabalho", IconType.BootstrapIcon),
        new("pin-angle", "Fixado", "Organização e Trabalho", IconType.BootstrapIcon),
        new("box-seam", "Arquivo", "Organização e Trabalho", IconType.BootstrapIcon),

        // Ideias e Tecnologia
        new("lightbulb", "Ideia", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("rocket-takeoff", "Lançamento", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("cpu", "Processamento", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("terminal", "Terminal", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("code-square", "Código", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("braces", "JSON / Chaves", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("database", "Banco de dados", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("bug", "Bugs", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("git", "Git", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("globe", "Web", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("cloud", "Nuvem", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("shield-lock", "Segurança", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("key", "Chaves / Acesso", "Ideias e Tecnologia", IconType.BootstrapIcon),
        new("wrench-adjustable", "Ferramentas", "Ideias e Tecnologia", IconType.BootstrapIcon),

        // Vida e Produtividade
        new("house", "Casa", "Vida e Produtividade", IconType.BootstrapIcon),
        new("calendar-event", "Agenda", "Vida e Produtividade", IconType.BootstrapIcon),
        new("clock", "Horários", "Vida e Produtividade", IconType.BootstrapIcon),
        new("alarm", "Lembrete", "Vida e Produtividade", IconType.BootstrapIcon),
        new("heart", "Saúde / Favorito", "Vida e Produtividade", IconType.BootstrapIcon),
        new("trophy", "Meta / Conquista", "Vida e Produtividade", IconType.BootstrapIcon),
        new("music-note-beamed", "Música", "Vida e Produtividade", IconType.BootstrapIcon),
        new("camera", "Fotos", "Vida e Produtividade", IconType.BootstrapIcon),
        new("image", "Imagem", "Vida e Produtividade", IconType.BootstrapIcon),
        new("film", "Vídeos", "Vida e Produtividade", IconType.BootstrapIcon),
        new("cart", "Compras", "Vida e Produtividade", IconType.BootstrapIcon),
        new("wallet2", "Finanças", "Vida e Produtividade", IconType.BootstrapIcon),
        new("graph-up-arrow", "Crescimento", "Vida e Produtividade", IconType.BootstrapIcon),
        new("compass", "Explorar", "Vida e Produtividade", IconType.BootstrapIcon),
        new("map", "Viagem / Mapa", "Vida e Produtividade", IconType.BootstrapIcon),
        new("sun", "Dia / Energia", "Vida e Produtividade", IconType.BootstrapIcon),
        new("moon-stars", "Noite", "Vida e Produtividade", IconType.BootstrapIcon),
        new("cup-hot", "Café / Pausa", "Vida e Produtividade", IconType.BootstrapIcon),
        new("mortarboard", "Estudos", "Vida e Produtividade", IconType.BootstrapIcon),
        new("airplane", "Viagens", "Vida e Produtividade", IconType.BootstrapIcon),
        new("flag", "Prioridade", "Vida e Produtividade", IconType.BootstrapIcon),
        new("lightning-charge", "Rápido", "Vida e Produtividade", IconType.BootstrapIcon),
        new("stars", "Destaques", "Vida e Produtividade", IconType.BootstrapIcon),
        new("palette", "Design", "Vida e Produtividade", IconType.BootstrapIcon)
    ];

    public static IReadOnlyList<IconCatalogEntry> Emojis { get; } =
    [
        // Notas e Ideias
        new("📝", "Nota", "Notas e Ideias", IconType.Emoji),
        new("📓", "Caderno", "Notas e Ideias", IconType.Emoji),
        new("📘", "Caderno azul", "Notas e Ideias", IconType.Emoji),
        new("📗", "Caderno verde", "Notas e Ideias", IconType.Emoji),
        new("📙", "Caderno laranja", "Notas e Ideias", IconType.Emoji),
        new("📚", "Livros", "Notas e Ideias", IconType.Emoji),
        new("💡", "Ideia", "Notas e Ideias", IconType.Emoji),
        new("🧠", "Cérebro / Estudo", "Notas e Ideias", IconType.Emoji),
        new("✍️", "Escrita", "Notas e Ideias", IconType.Emoji),
        new("📌", "Fixado", "Notas e Ideias", IconType.Emoji),
        new("🔖", "Marcador", "Notas e Ideias", IconType.Emoji),
        new("🗂️", "Arquivo", "Notas e Ideias", IconType.Emoji),

        // Objetos e Trabalho
        new("💼", "Trabalho", "Objetos e Trabalho", IconType.Emoji),
        new("💻", "Computador", "Objetos e Trabalho", IconType.Emoji),
        new("🖥️", "Desktop", "Objetos e Trabalho", IconType.Emoji),
        new("📱", "Celular", "Objetos e Trabalho", IconType.Emoji),
        new("🛠️", "Ferramentas", "Objetos e Trabalho", IconType.Emoji),
        new("⚙️", "Configuração", "Objetos e Trabalho", IconType.Emoji),
        new("🔐", "Segurança", "Objetos e Trabalho", IconType.Emoji),
        new("📅", "Calendário", "Objetos e Trabalho", IconType.Emoji),
        new("📊", "Relatório", "Objetos e Trabalho", IconType.Emoji),
        new("💰", "Finanças", "Objetos e Trabalho", IconType.Emoji),
        new("📦", "Pacote", "Objetos e Trabalho", IconType.Emoji),
        new("🔗", "Link", "Objetos e Trabalho", IconType.Emoji),

        // Expressões
        new("😀", "Feliz", "Expressões", IconType.Emoji),
        new("😊", "Sorriso", "Expressões", IconType.Emoji),
        new("🤔", "Pensativo", "Expressões", IconType.Emoji),
        new("🥳", "Celebração", "Expressões", IconType.Emoji),
        new("😎", "Confiante", "Expressões", IconType.Emoji),
        new("🙌", "Sucesso", "Expressões", IconType.Emoji),
        new("👏", "Parabéns", "Expressões", IconType.Emoji),
        new("👍", "Aprovado", "Expressões", IconType.Emoji),
        new("❤️", "Favorito", "Expressões", IconType.Emoji),
        new("🔥", "Importante", "Expressões", IconType.Emoji),

        // Natureza e Clima
        new("🦊", "Raposa", "Natureza e Clima", IconType.Emoji),
        new("🌿", "Planta", "Natureza e Clima", IconType.Emoji),
        new("🌱", "Crescimento", "Natureza e Clima", IconType.Emoji),
        new("☀️", "Sol", "Natureza e Clima", IconType.Emoji),
        new("🌙", "Lua", "Natureza e Clima", IconType.Emoji),
        new("⭐", "Estrela", "Natureza e Clima", IconType.Emoji),
        new("🌈", "Arco-íris", "Natureza e Clima", IconType.Emoji),
        new("🌊", "Oceano", "Natureza e Clima", IconType.Emoji),

        // Atividades e Metas
        new("🚀", "Foguete / Projeto", "Atividades e Metas", IconType.Emoji),
        new("🎯", "Objetivo", "Atividades e Metas", IconType.Emoji),
        new("🏆", "Troféu", "Atividades e Metas", IconType.Emoji),
        new("🎨", "Design / Arte", "Atividades e Metas", IconType.Emoji),
        new("🎵", "Música", "Atividades e Metas", IconType.Emoji),
        new("✈️", "Viagem", "Atividades e Metas", IconType.Emoji),
        new("🏠", "Casa", "Atividades e Metas", IconType.Emoji),
        new("☕", "Café", "Atividades e Metas", IconType.Emoji),

        // Símbolos
        new("✅", "Concluído", "Símbolos", IconType.Emoji),
        new("⚠️", "Atenção", "Símbolos", IconType.Emoji),
        new("❗", "Urgente", "Símbolos", IconType.Emoji),
        new("❓", "Dúvida", "Símbolos", IconType.Emoji),
        new("💎", "Destaque", "Símbolos", IconType.Emoji),
        new("⚡", "Rápido", "Símbolos", IconType.Emoji),
        new("🏷️", "Tag", "Símbolos", IconType.Emoji),
        new("✨", "Novo", "Símbolos", IconType.Emoji)
    ];

    public static string GetBootstrapAssetUri(string? iconKey)
    {
        string safeKey = string.IsNullOrWhiteSpace(iconKey) ? "file-earmark-text" : iconKey.Trim();
        return $"avares://FoxyNotes.UI/Assets/Icons/Bootstrap/{safeKey}.svg";
    }

    public static IReadOnlyList<IconCatalogEntry> Filter(
        IconType type,
        string? category,
        string? searchQuery)
    {
        IEnumerable<IconCatalogEntry> source = type == IconType.BootstrapIcon ? BootstrapIcons : Emojis;

        if (!string.IsNullOrWhiteSpace(category) &&
            !string.Equals(category, "Todas", StringComparison.OrdinalIgnoreCase))
        {
            source = source.Where(e => string.Equals(e.Category, category, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            string query = searchQuery.Trim();
            source = source.Where(e =>
                e.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Key.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Category.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        return source.ToList();
    }
}
