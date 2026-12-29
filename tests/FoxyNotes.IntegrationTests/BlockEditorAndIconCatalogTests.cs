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
    [InlineData("\\# ", NoteBlockType.Heading1, false)]
    [InlineData("\\## ", NoteBlockType.Heading2, false)]
    [InlineData("\\### ", NoteBlockType.Heading3, false)]
    [InlineData("\\- ", NoteBlockType.BulletedList, false)]
    [InlineData("\\1. ", NoteBlockType.NumberedList, false)]
    [InlineData("\\[] ", NoteBlockType.Checklist, false)]
    [InlineData("\\[x] ", NoteBlockType.Checklist, true)]
    [InlineData("\\> ", NoteBlockType.Quote, false)]
    [InlineData("\\```", NoteBlockType.Code, false)]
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

    [Theory]
    [InlineData("# ")]
    [InlineData("## ")]
    [InlineData("### ")]
    [InlineData("- ")]
    [InlineData("* ")]
    [InlineData("1. ")]
    [InlineData("[] ")]
    [InlineData("[ ] ")]
    [InlineData("[x] ")]
    [InlineData("> ")]
    [InlineData("```")]
    [InlineData("---")]
    [InlineData("todo Comprar café")]
    [InlineData("h1 Título sem barra")]
    public void Unescaped_Prefixes_Should_Remain_Literal_Paragraph_Text(string input)
    {
        var blockVm = new NoteBlockViewModel(NoteBlock.Paragraph()) { IsEditing = true };

        blockVm.RawMarkupText = input;

        Assert.Equal(NoteBlockType.Paragraph, blockVm.BlockType);
        Assert.Equal(input, blockVm.RawMarkupText);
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

    [Theory]
    [InlineData("\\# ", NoteBlockType.Heading1, false, "")]
    [InlineData("\\## ", NoteBlockType.Heading2, false, "")]
    [InlineData("\\### ", NoteBlockType.Heading3, false, "")]
    [InlineData("\\- ", NoteBlockType.BulletedList, false, "")]
    [InlineData("\\* ", NoteBlockType.BulletedList, false, "")]
    [InlineData("\\1. ", NoteBlockType.NumberedList, false, "")]
    [InlineData("\\[] ", NoteBlockType.Checklist, false, "")]
    [InlineData("\\[ ] ", NoteBlockType.Checklist, false, "")]
    [InlineData("\\[x] ", NoteBlockType.Checklist, true, "")]
    [InlineData("\\> ", NoteBlockType.Quote, false, "")]
    [InlineData("\\```", NoteBlockType.Code, false, "")]
    [InlineData("\\h1 Meu Título", NoteBlockType.Heading1, false, "Meu Título")]
    [InlineData("\\code Console.WriteLine();", NoteBlockType.Code, false, "Console.WriteLine();")]
    [InlineData("\\todo Comprar café", NoteBlockType.Checklist, false, "Comprar café")]
    public void Backslash_And_Prefixed_Aliases_Should_Activate_Block_And_Remove_Alias(
        string input,
        NoteBlockType expectedType,
        bool expectedChecked,
        string expectedRemainingText)
    {
        var editor = new NoteEditorViewModel();
        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            "Nota",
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

        NoteBlockViewModel? notifiedBlock = null;
        editor.ShortcutAppliedRequested += b => notifiedBlock = b;

        NoteBlockViewModel block = Assert.Single(editor.Blocks);
        block.IsEditing = true;
        block.RawMarkupText = input;

        Assert.Equal(expectedType, block.BlockType);
        Assert.Equal(expectedChecked, block.IsChecked);
        Assert.Equal(expectedRemainingText, block.RawMarkupText);
        Assert.Same(block, notifiedBlock);

        if (expectedType == NoteBlockType.NumberedList)
        {
            Assert.Equal("1.", block.ListNumberLabel);
        }
    }

    [Fact]
    public void Backslash_Divider_And_Shortcut_From_Active_List_Should_Work_And_Erase_Alias()
    {
        var editor = new NoteEditorViewModel();
        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            "Nota",
            new NoteDocument(NoteDocument.CurrentSchemaVersion, [NoteBlock.Checklist("")]),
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

        NoteBlockViewModel first = editor.Blocks[0];
        first.RawMarkupText = "\\h2 Convertido";
        Assert.Equal(NoteBlockType.Heading2, first.BlockType);
        Assert.Equal("Convertido", first.RawMarkupText);

        var divBlock = new NoteBlockViewModel(NoteBlock.Paragraph());
        int divTriggered = 0;
        divBlock.DividerShortcutTriggered += _ => divTriggered++;
        divBlock.RawMarkupText = "\\---";
        Assert.Equal(NoteBlockType.Divider, divBlock.BlockType);
        Assert.Equal(string.Empty, divBlock.RawMarkupText);
        Assert.Equal(1, divTriggered);
    }

    [Fact]
    public void ShiftEnter_ApplySoftLineBreak_Should_Keep_Same_Container_And_Checklist_State()
    {
        var editor = new NoteEditorViewModel();
        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            "Checklist Multilinha",
            new NoteDocument(
                NoteDocument.CurrentSchemaVersion,
                [
                    NoteBlock.Checklist("Comprar café", isChecked: true),
                    NoteBlock.Paragraph("Linha 1"),
                    NoteBlock.NumberedList("Passo A")
                ]),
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

        // 1. Checklist + Shift+Enter -> adds a NEW checkbox line INSIDE the exact same container
        NoteBlockViewModel checkBlock = editor.Blocks[0];
        editor.SetActiveBlock(checkBlock, checkBlock.Lines[0]);
        int checkResult = editor.ApplySoftLineBreak(
            checkBlock,
            checkBlock.Lines[0],
            checkBlock.Lines[0].RawMarkupText.Length,
            checkBlock.Lines[0].RawMarkupText.Length);

        Assert.Equal(-1, checkResult);
        Assert.Equal(3, editor.Blocks.Count);
        Assert.Equal(2, checkBlock.Lines.Count);
        Assert.True(checkBlock.Lines[0].IsChecked);
        Assert.False(checkBlock.Lines[1].IsChecked);
        Assert.Same(checkBlock.Lines[1], checkBlock.ActiveLine);
        checkBlock.Lines[1].SetRawTextSilent("Filtro nº 103");

        // 2. Paragraph + Shift+Enter -> inserts newline inside same paragraph container
        NoteBlockViewModel paraBlock = editor.Blocks[1];
        int paraCaret = editor.ApplySoftLineBreak(paraBlock, paraBlock.RawMarkupText.Length, paraBlock.RawMarkupText.Length);
        Assert.Equal("Linha 1\n", paraBlock.RawMarkupText);
        Assert.Equal("Linha 1\n".Length, paraCaret);
        paraBlock.SetRawTextWithoutShortcut("Linha 1\nLinha 2");

        // 3. NumberedList + Shift+Enter -> generates item 2. inside the SAME container
        NoteBlockViewModel numBlock = editor.Blocks[2];
        editor.SetActiveBlock(numBlock, numBlock.Lines[0]);
        editor.ApplySoftLineBreak(numBlock, numBlock.Lines[0], numBlock.Lines[0].RawMarkupText.Length, numBlock.Lines[0].RawMarkupText.Length);
        Assert.Equal(2, numBlock.Lines.Count);
        Assert.Equal("1.", numBlock.Lines[0].ListNumberLabel);
        Assert.Equal("2.", numBlock.Lines[1].ListNumberLabel);
        numBlock.Lines[1].SetRawTextSilent("Passo B");

        // Round-trip through JSON compression/decompression
        NoteDocument serialized = editor.BuildDocument();
        NoteDocument restored = NoteDocument.FromJson(serialized.ToJson());
        Assert.Equal(3, restored.Blocks.Count);

        NoteBlock restoredCheck = restored.Blocks[0];
        Assert.Equal(NoteBlockType.Checklist, restoredCheck.Type);
        Assert.True(restoredCheck.IsChecked);
        Assert.NotNull(restoredCheck.ExtraItems);
        Assert.Single(restoredCheck.ExtraItems!);
        Assert.Equal("Filtro nº 103", restoredCheck.ExtraItems![0].ExtractPlainText());
        Assert.False(restoredCheck.ExtraItems![0].IsChecked);
        Assert.Equal("Comprar café\nFiltro nº 103", restoredCheck.ExtractPlainText());

        NoteBlock restoredPara = restored.Blocks[1];
        Assert.Equal("Linha 1\nLinha 2", restoredPara.ExtractPlainText());

        NoteBlock restoredNum = restored.Blocks[2];
        Assert.Equal("Passo A\nPasso B", restoredNum.ExtractPlainText());

        // Backspace at start of second line inside Checklist merges back into line 1 of same container
        editor.HandleLineBackspaceAtStart(checkBlock, checkBlock.Lines[1]);
        Assert.Single(checkBlock.Lines);
        Assert.Equal("Comprar caféFiltro nº 103", checkBlock.Lines[0].RawMarkupText);
    }

    [Fact]
    public void Only_Escaped_Checklist_Shortcut_Should_Transform_And_Clear_Alias()
    {
        var unescaped = new NoteBlockViewModel(NoteBlock.Paragraph()) { IsEditing = true };
        unescaped.RawMarkupText = "[] ";
        Assert.Equal(NoteBlockType.Paragraph, unescaped.BlockType);
        Assert.Equal("[] ", unescaped.RawMarkupText);

        var escaped = new NoteBlockViewModel(NoteBlock.Paragraph()) { IsEditing = true };
        escaped.RawMarkupText = "\\[] ";
        Assert.Equal(NoteBlockType.Checklist, escaped.BlockType);
        Assert.Equal(string.Empty, escaped.RawMarkupText);
        Assert.Single(escaped.Lines);
        Assert.Equal(string.Empty, escaped.Lines[0].RawMarkupText);
        Assert.True(escaped.Lines[0].IsEditing);
    }

    [Fact]
    public void AdaptiveToolbar_Should_Fit_All_When_Wide_And_Overflow_Cleanly_Without_Trailing_Separator()
    {
        var items = new List<(double Width, bool IsSeparator)>
        {
            (30, false), (30, false), (13, true),
            (30, false), (30, false), (13, true),
            (30, false), (30, false)
        };

        // Wide toolbar fits every item (total = 6*30 + 2*13 + 7*2 = 220)
        int wideVisible = FoxyNotes.UI.Controls.NoteEditorControl.ComputeVisibleToolbarCount(items, availableWidth: 250, itemSpacing: 2, overflowButtonReservedWidth: 38);
        Assert.Equal(items.Count, wideVisible);

        // Narrower width (e.g. budget = 160 - 38 = 122) stops cleanly without leaving a trailing separator
        int narrowVisible = FoxyNotes.UI.Controls.NoteEditorControl.ComputeVisibleToolbarCount(items, availableWidth: 160, itemSpacing: 2, overflowButtonReservedWidth: 38);
        Assert.True(narrowVisible > 0 && narrowVisible < items.Count);
        Assert.False(items[narrowVisible - 1].IsSeparator);

        // Very narrow mobile-like width keeps at least first tools without overflowing
        int tinyVisible = FoxyNotes.UI.Controls.NoteEditorControl.ComputeVisibleToolbarCount(items, availableWidth: 105, itemSpacing: 2, overflowButtonReservedWidth: 38);
        Assert.Equal(2, tinyVisible);
    }

    [Fact]
    public void ApplyHighlightCommand_Should_Highlight_Paragraph_And_ListLine_And_Persist_In_Document()
    {
        var editor = new NoteEditorViewModel();
        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            "Marcatexto",
            new NoteDocument(
                NoteDocument.CurrentSchemaVersion,
                [
                    NoteBlock.Paragraph("Texto importante"),
                    NoteBlock.Checklist("Revisar contrato")
                ]),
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

        editor.SetActiveBlock(editor.Blocks[0]);
        editor.ApplyHighlightCommand.Execute("green");
        Assert.Equal("green", editor.ActiveHighlightColor);
        Assert.Equal("<mark=verde>Texto importante</mark>", editor.Blocks[0].RawMarkupText);
        Assert.Equal("Texto importante", editor.Blocks[0].EditableText);
        Assert.Equal(new TextHighlightSpan(0, 16, "green"), Assert.Single(editor.Blocks[0].HighlightSpans));

        editor.SetActiveBlock(editor.Blocks[1], editor.Blocks[1].Lines[0]);
        editor.ApplyHighlightCommand.Execute("red");
        Assert.Equal("<mark=vermelho>Revisar contrato</mark>", editor.Blocks[1].Lines[0].RawMarkupText);
        Assert.Equal("Revisar contrato", editor.Blocks[1].Lines[0].EditableText);
        Assert.Equal(new TextHighlightSpan(0, 16, "red"), Assert.Single(editor.Blocks[1].Lines[0].HighlightSpans));

        // Sequential typing inside EditableText keeps HighlightSpans adjusted without exposing <mark> tags
        editor.Blocks[0].EditableText = "Novo Texto importante";
        Assert.DoesNotContain("<mark", editor.Blocks[0].EditableText, StringComparison.Ordinal);
        Assert.Equal(new TextHighlightSpan(5, 16, "green"), Assert.Single(editor.Blocks[0].HighlightSpans));
        editor.Blocks[0].EditableText = "Novo Texto importante!";
        Assert.Equal(new TextHighlightSpan(5, 16, "green"), Assert.Single(editor.Blocks[0].HighlightSpans));
        editor.Blocks[0].EditableText = "Novo Texto importante";
        editor.Blocks[0].EditableText = "Texto importante";
        Assert.Equal(new TextHighlightSpan(0, 16, "green"), Assert.Single(editor.Blocks[0].HighlightSpans));

        NoteDocument saved = editor.BuildDocument();
        NoteDocument restored = NoteDocument.FromJson(saved.ToJson());
        Assert.Equal("green", restored.Blocks[0].Runs[0].HighlightColor);
        Assert.Equal("red", restored.Blocks[1].Runs[0].HighlightColor);

        // Removing highlight clears back cleanly
        editor.SetActiveBlock(editor.Blocks[0]);
        editor.ApplyHighlightCommand.Execute("clear");
        Assert.Equal("Texto importante", editor.Blocks[0].RawMarkupText);
        Assert.Equal("Texto importante", editor.Blocks[0].EditableText);
        Assert.Empty(editor.Blocks[0].HighlightSpans);
    }

    [Fact]
    public async Task ToggleHighlight_And_UndoRedo_Should_Restore_Previous_Highlight_Split_And_Delete_States()
    {
        var editor = new NoteEditorViewModel();
        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            "Nota Undo",
            new NoteDocument(
                NoteDocument.CurrentSchemaVersion,
                [
                    NoteBlock.Paragraph("Primeiro parágrafo"),
                    NoteBlock.Paragraph("Segundo parágrafo")
                ]),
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

        // 1. Toggle highlight ON -> Toggle highlight OFF
        editor.SetActiveBlock(editor.Blocks[0]);
        editor.ToggleHighlightCommand.Execute(null);
        Assert.Equal("<mark=amarelo>Primeiro parágrafo</mark>", editor.Blocks[0].RawMarkupText);
        Assert.True(editor.CanUndo);

        editor.ToggleHighlightCommand.Execute(null);
        Assert.Equal("Primeiro parágrafo", editor.Blocks[0].RawMarkupText);

        // 2. Delete block 1 -> Undo restores deleted block -> Undo unmarks/marks cleanly -> Redo reapplies
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<NoteBlockViewModel?>)editor.DeleteBlockCommand).ExecuteAsync(editor.Blocks[1]);
        Assert.Single(editor.Blocks);

        Assert.True(editor.UndoCommand.CanExecute(null));
        editor.UndoCommand.Execute(null);
        Assert.Equal(2, editor.Blocks.Count);
        Assert.Equal("Segundo parágrafo", editor.Blocks[1].RawMarkupText);

        editor.UndoCommand.Execute(null);
        Assert.Equal("<mark=amarelo>Primeiro parágrafo</mark>", editor.Blocks[0].RawMarkupText);

        editor.UndoCommand.Execute(null);
        Assert.Equal("Primeiro parágrafo", editor.Blocks[0].RawMarkupText);
        Assert.False(editor.CanUndo);

        Assert.True(editor.CanRedo);
        editor.RedoCommand.Execute(null);
        Assert.Equal("<mark=amarelo>Primeiro parágrafo</mark>", editor.Blocks[0].RawMarkupText);
    }

    [Fact]
    public void ExitingEditMode_Should_Normalize_Pasted_MarkTags_And_Keep_Multiline_EditableText_Clean()
    {
        var editor = new NoteEditorViewModel();
        const string multiMarkup =
            "Narrativa inicial\n\n<mark=laranja>[B-ROLL: Vice City]</mark>\n\n<mark=amarelo>[B-ROLL: San Andreas]\n</mark>";
        editor.LoadNote(new FoxyNotes.Application.Models.NoteDetailDto(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Geral",
            "#6366F1",
            "Multiline",
            new NoteDocument(NoteDocument.CurrentSchemaVersion, [new NoteBlock(Guid.CreateVersion7(), NoteBlockType.Paragraph, InlineMarkupParser.Parse(multiMarkup))]),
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

        NoteBlockViewModel block = editor.Blocks[0];
        Assert.DoesNotContain("<mark", block.EditableText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, block.HighlightSpans.Count);

        // Simulate user pasting literal <mark=azul>...</mark> while editing, then blurring and returning
        block.IsEditing = true;
        block.EditableText = block.EditableText + "\n<mark=azul>Novo trecho</mark>";
        block.IsEditing = false;

        Assert.DoesNotContain("<mark", block.EditableText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, block.HighlightSpans.Count);
        Assert.Equal("blue", block.HighlightSpans[2].ColorKey);
    }
}
