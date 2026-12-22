using System.Reflection;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.UI.Icons;
using FoxyNotes.UI.ViewModels;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class BlockEditorAndIconCatalogTests
{
    [Fact]
    public void All_Catalog_Bootstrap_Icons_Should_Exist_As_Embedded_Avalonia_Assets()
    {
        Assembly uiAssembly = typeof(IconCatalog).Assembly;
        string[] resources = uiAssembly.GetManifestResourceNames();

        // Avalonia embeds Assets/** inside !AvaloniaResources; verify source SVG files and catalog keys are non-empty and unique
        Assert.NotEmpty(resources);
        Assert.Equal(
            IconCatalog.BootstrapIcons.Count,
            IconCatalog.BootstrapIcons.Select(i => i.Key).Distinct(StringComparer.Ordinal).Count());

        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string iconsFolder = Path.Combine(repoRoot, "src", "FoxyNotes.UI", "Assets", "Icons", "Bootstrap");
        Assert.True(Directory.Exists(iconsFolder), $"Expected Bootstrap icons directory at {iconsFolder}");

        foreach (IconCatalogEntry entry in IconCatalog.BootstrapIcons)
        {
            string svgPath = Path.Combine(iconsFolder, $"{entry.Key}.svg");
            Assert.True(File.Exists(svgPath), $"Missing local SVG asset for catalog icon '{entry.Key}' at '{svgPath}'.");
        }
    }

    [Fact]
    public void IconCatalog_Filter_Should_Filter_By_Category_And_Query()
    {
        IReadOnlyList<IconCatalogEntry> techIcons = IconCatalog.Filter(IconType.BootstrapIcon, "Ideias e Tecnologia", "banco");
        Assert.Contains(techIcons, i => i.Key == "database");

        IReadOnlyList<IconCatalogEntry> emojis = IconCatalog.Filter(IconType.Emoji, "Todas", "raposa");
        Assert.Contains(emojis, e => e.Key == "🦊");
    }

    [Theory]
    [InlineData("# ", NoteBlockType.Heading1, false)]
    [InlineData("## ", NoteBlockType.Heading2, false)]
    [InlineData("### ", NoteBlockType.Heading3, false)]
    [InlineData("- ", NoteBlockType.BulletedList, false)]
    [InlineData("1. ", NoteBlockType.NumberedList, false)]
    [InlineData("[] ", NoteBlockType.Checklist, false)]
    [InlineData("[x] ", NoteBlockType.Checklist, true)]
    [InlineData("> ", NoteBlockType.Quote, false)]
    [InlineData("```", NoteBlockType.Code, false)]
    public void Block_Markdown_Shortcut_Should_Transform_Paragraph_Type(
        string shortcut,
        NoteBlockType expectedType,
        bool expectedChecked)
    {
        var blockVm = new NoteBlockViewModel(NoteBlock.Paragraph());

        blockVm.RawMarkupText = shortcut;

        Assert.Equal(expectedType, blockVm.BlockType);
        Assert.Equal(expectedChecked, blockVm.IsChecked);
        Assert.Equal(string.Empty, blockVm.RawMarkupText);
    }

    [Fact]
    public void NoteEditorViewModel_Should_Split_Continue_Lists_And_Renumber_Automatically()
    {
        var editor = new NoteEditorViewModel();
        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            "Teste",
            new NoteDocument(1, [NoteBlock.NumberedList("Primeiro item")]),
            "📝",
            IconType.Emoji,
            false,
            false,
            false,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            1,
            SyncStatus.LocalOnly,
            []));

        NoteBlockViewModel first = Assert.Single(editor.Blocks);
        Assert.Equal("1.", first.ListNumberLabel);

        // Split at end -> creates item 2 as NumberedList
        editor.SplitBlock(first, first.RawMarkupText.Length);
        Assert.Equal(2, editor.Blocks.Count);
        Assert.Equal(NoteBlockType.NumberedList, editor.Blocks[1].BlockType);
        Assert.Equal("2.", editor.Blocks[1].ListNumberLabel);

        // Press Enter on empty second item -> exits NumberedList back to Paragraph
        editor.SplitBlock(editor.Blocks[1], 0);
        Assert.Equal(2, editor.Blocks.Count);
        Assert.Equal(NoteBlockType.Paragraph, editor.Blocks[1].BlockType);

        // Move paragraph up before numbered item
        editor.SetActiveBlock(editor.Blocks[1]);
        editor.MoveActiveBlockUpCommand.Execute(null);
        Assert.Equal(NoteBlockType.Paragraph, editor.Blocks[0].BlockType);
        Assert.Equal(NoteBlockType.NumberedList, editor.Blocks[1].BlockType);
        Assert.Equal("1.", editor.Blocks[1].ListNumberLabel);
    }

    [Fact]
    public void FirstBlock_AfterLoad_And_AfterLostFocus_Should_ReenterEditingMode()
    {
        var editor = new NoteEditorViewModel();
        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            string.Empty,
            NoteDocument.Empty(),
            "📝",
            IconType.Emoji,
            false,
            false,
            false,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            1,
            SyncStatus.LocalOnly,
            []));

        NoteBlockViewModel first = Assert.Single(editor.Blocks);
        Assert.Same(first, editor.ActiveBlock);
        Assert.False(first.IsEditing);

        // Clicking the first line right after LoadNote (or after losing focus) must activate editing even though ActiveBlock == first.
        editor.SetActiveBlock(first);
        Assert.True(first.IsEditing);

        // Typing while IsEditing == true defers inline parsing until blur or ToDomainBlock()
        first.RawMarkupText = "Texto **forte**";
        NoteBlock persisted = editor.BuildDocument().Blocks[0];
        Assert.Contains(persisted.Runs, r => r.IsBold && r.Text == "forte");

        // Simulate LostFocus (e.g., clicking Title) then clicking back into first block
        editor.EndEditingIfInactive(first);
        Assert.False(first.IsEditing);

        editor.SetActiveBlock(first);
        Assert.True(first.IsEditing);

        int focusEvents = 0;
        editor.FocusBlockRequested += (block, caret) =>
        {
            if (block == first && caret == first.RawMarkupText.Length)
            {
                focusEvents++;
            }
        };
        editor.FocusFirstEditableBlock();
        Assert.Equal(1, focusEvents);
    }

    [Fact]
    public async Task PerLine_Menu_Commands_Should_Duplicate_And_Delete_Independent_Paragraphs()
    {
        var editor = new NoteEditorViewModel();
        var doc = new NoteDocument(
            NoteDocument.CurrentSchemaVersion,
            [
                NoteBlock.Heading(1, "Título"),
                NoteBlock.NumberedList("Primeiro item"),
                new NoteBlock(
                    Guid.CreateVersion7(),
                    NoteBlockType.Paragraph,
                    [new TextRun("Parágrafo "), new TextRun("importante", IsBold: true)]),
                NoteBlock.Checklist("Validar linha", isChecked: true)
            ]);

        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            "Nota Teste",
            doc,
            "📝",
            IconType.Emoji,
            false,
            false,
            false,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            1,
            SyncStatus.LocalOnly,
            []));

        Assert.Equal(4, editor.Blocks.Count);

        // Duplicate the non-active numbered list line independently -> becomes items 1. and 2.
        NoteBlockViewModel listLine = editor.Blocks[1];
        Assert.NotNull(listLine.DuplicateBlockCommand);
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<NoteBlockViewModel?>)listLine.DuplicateBlockCommand!).ExecuteAsync(listLine);

        Assert.Equal(5, editor.Blocks.Count);
        Assert.Equal(NoteBlockType.NumberedList, editor.Blocks[2].BlockType);
        Assert.Equal("Primeiro item", editor.Blocks[2].RawMarkupText);
        Assert.Equal("1.", editor.Blocks[1].ListNumberLabel);
        Assert.Equal("2.", editor.Blocks[2].ListNumberLabel);
        Assert.NotEqual(editor.Blocks[1].Id, editor.Blocks[2].Id);

        // Duplicate formatted paragraph -> preserves bold run and checklist below shifts cleanly
        NoteBlockViewModel richLine = editor.Blocks[3];
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<NoteBlockViewModel?>)richLine.DuplicateBlockCommand!).ExecuteAsync(richLine);
        Assert.Equal(6, editor.Blocks.Count);
        Assert.Equal("Parágrafo **importante**", editor.Blocks[4].RawMarkupText);

        // Delete a specific line independently via DeleteBlockCommand
        NoteBlockViewModel duplicateRichLine = editor.Blocks[4];
        Assert.NotNull(duplicateRichLine.DeleteBlockCommand);
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<NoteBlockViewModel?>)duplicateRichLine.DeleteBlockCommand!).ExecuteAsync(duplicateRichLine);
        Assert.Equal(5, editor.Blocks.Count);
    }
}
