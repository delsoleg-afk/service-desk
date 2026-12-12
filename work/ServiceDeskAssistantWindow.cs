// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class ServiceDeskAssistantWindow : WindowsToolWindow
{
    internal const string Title = "Assistente InfoAzi";

    internal sealed class Tool
    {
        internal readonly string Title, Description;
        internal readonly Func<Form> Create;
        internal readonly CleanerIcon Icon;
        private readonly string[] headline, details;

        internal Tool(string title, string description, Func<Form> create, string keywords, CleanerIcon icon)
        {
            Title = title;
            Description = description;
            Create = create;
            Icon = icon;
            headline = Words(title + " " + keywords);
            details = Words(description);
        }

        internal int Score(string[] request)
        {
            return request.Sum(word => headline.Contains(word) ? 5 :
                headline.Any(candidate => candidate.StartsWith(word, StringComparison.Ordinal)) ? 3 :
                details.Contains(word) ? 1 : 0);
        }

        public override string ToString() { return Title; }
    }

    private static readonly HashSet<string> Common = new HashSet<string>(
        ("che mi la le gli del della delle un uno una voglio vorrei posso fare come mio mia pc computer con per sul sulla tra " +
         "il i a e the my i want can please to and a an with for on of in windows").Split(' '));
    private readonly Tool[] tools;
    private readonly TextBox request;
    private readonly ListBox results;
    private readonly Label resultsTitle, recommendation, explanation;
    private readonly Control preview;
    private readonly Button open, suggest;
    private bool suggesting;

    internal ServiceDeskAssistantWindow(IEnumerable<Tool> available) : base(Title, null)
    {
        tools = available.ToArray();
        ClientSize = new Size(950, 640);
        MinimumSize = new Size(680, 570);
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = Padding.Empty };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        request = new TextBox
        {
            Name = "AssistantRequest", AccessibleName = Locale.Text("Come posso aiutarti?"), Dock = DockStyle.Top,
            MaxLength = 180, BorderStyle = BorderStyle.None, BackColor = CleanerTheme.Paper, ForeColor = CleanerTheme.PaperText
        };
        var search = SearchPanel();
        content.Controls.Add(search, 0, 0);
        content.SetColumnSpan(search, 2);

        resultsTitle = SectionLabel("Tutte le funzioni");
        content.Controls.Add(resultsTitle, 0, 1);
        content.Controls.Add(SectionLabel("Funzione selezionata"), 1, 1);

        results = new ListBox
        {
            Name = "AssistantFunctions", AccessibleName = Locale.Text("Funzioni suggerite"), Dock = DockStyle.Fill,
            IntegralHeight = false, HorizontalScrollbar = true, Margin = new Padding(0, 0, 15, 0),
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = CleanerTheme.Scale(40), BorderStyle = BorderStyle.FixedSingle,
            BackColor = CleanerTheme.Paper, ForeColor = CleanerTheme.PaperText
        };
        results.DrawItem += DrawFunction;
        content.Controls.Add(results, 0, 2);
        var card = new CleanerFeaturePanel
        {
            Dock = DockStyle.Top, RowCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(16, 15, 16, 11), Margin = Padding.Empty
        };
        card.RowStyles.Clear();
        for (int row = 0; row < card.RowCount; row++) card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        preview = new PictureBox { Size = new Size(40, 40), Margin = new Padding(0, 0, 9, 0),
            TabStop = false, BackColor = Color.Transparent };
        preview.Paint += (sender, args) =>
        {
            var selected = results.SelectedItem as Tool;
            CleanerButton.PaintIconBadge(args.Graphics, selected == null ? CleanerIcon.Spark : selected.Icon, preview.ClientRectangle);
        };
        recommendation = new Label
        {
            Font = CleanerTheme.Heading, AutoSize = true, BackColor = Color.Transparent,
            Margin = Padding.Empty, UseMnemonic = false, Anchor = AnchorStyles.Left
        };
        explanation = new Label { AutoSize = true, BackColor = Color.Transparent, ForeColor = CleanerTheme.Muted,
            Margin = new Padding(0, 0, 0, 12), UseMnemonic = false };
        var cardHeader = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top, BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 9) };
        cardHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cardHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cardHeader.Controls.Add(preview, 0, 0);
        cardHeader.Controls.Add(recommendation, 1, 0);
        card.Controls.Add(cardHeader, 0, 0);
        card.Controls.Add(explanation, 0, 1);
        card.ClientSizeChanged += (sender, args) =>
        {
            var width = new Size(Math.Max(90, card.ClientSize.Width - card.Padding.Horizontal), 0);
            explanation.MaximumSize = width;
            recommendation.MaximumSize = new Size(Math.Max(60, width.Width - preview.Width - preview.Margin.Horizontal), 0);
        };
        content.Controls.Add(card, 1, 2);
        LayoutPanel.Controls.Add(content, 0, 3);

        var close = AddFooterButton("Chiudi", (sender, args) => Close());
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        suggest = AddFooterButton("Suggerisci con Ollama", async (sender, args) => await SuggestAsync());
        suggest.AccessibleDescription = Locale.Text("Usa il modello Ollama installato sul computer per suggerire una funzione.");
        open = new CleanerButton("Apri lo strumento", true);
        open.Click += (sender, args) => OpenTool();
        CleanerTheme.StyleHomeAction(open, primary: true);
        card.Controls.Add(open, 0, 2);
        AcceptButton = open;
        request.TextChanged += (sender, args) =>
        {
            Status.Text = "";
            RefreshResults();
        };
        results.SelectedIndexChanged += (sender, args) => DescribeChoice();
        results.MouseDoubleClick += (sender, args) => { if (results.IndexFromPoint(args.Location) >= 0) OpenTool(); };
        Shown += (sender, args) => request.Focus();
        RefreshResults();
    }

    private Control SearchPanel()
    {
        var panel = new CleanerFeaturePanel { Dock = DockStyle.Top, Height = 128, ColumnCount = 2,
            Padding = new Padding(15, 12, 15, 8), Margin = new Padding(0, 0, 0, 13) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.RowStyles[0] = new RowStyle(SizeType.Percent, 100);
        var search = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 3,
            Margin = Padding.Empty, BackColor = Color.Transparent };
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < search.RowCount; row++) search.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var prompt = new Label { Text = request.AccessibleName, Font = CleanerTheme.FeatureTitle,
            BackColor = Color.Transparent, AutoSize = true, Margin = new Padding(0, 0, 0, 7) };
        search.Controls.Add(prompt, 0, 0);
        var field = new Panel { Dock = DockStyle.Top, Height = CleanerTheme.Scale(34), BorderStyle = BorderStyle.FixedSingle,
            BackColor = CleanerTheme.Paper, Padding = new Padding(9, 7, 9, 0), Margin = new Padding(0, 0, 0, 8) };
        field.Controls.Add(request);
        search.Controls.Add(field, 0, 1);
        var examples = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top, BackColor = Color.Transparent, Margin = Padding.Empty };
        AddExample(examples, "Libera spazio", "voglio liberare spazio sul disco");
        AddExample(examples, "Backup", "voglio fare un backup");
        AddExample(examples, "VPN Tailscale", "crea una VPN con Tailscale");
        search.Controls.Add(examples, 0, 2);
        panel.Controls.Add(search, 0, 0);
        var mascot = new PictureBox { Size = new Size(72, 90), SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent, Anchor = AnchorStyles.Top | AnchorStyles.Left, Margin = new Padding(15, 4, 3, 0) };
        InfoAziBrand.LoadAssistant(mascot);
        panel.Controls.Add(mascot, 1, 0);
        return panel;
    }

    private void AddExample(FlowLayoutPanel examples, string title, string value)
    {
        var button = new CleanerButton(title, singleLineLabel: true) { AccessibleDescription = Locale.Text(value),
            Cursor = Cursors.Hand };
        CleanerTheme.StyleHomeAction(button);
        button.Font = CleanerTheme.Body;
        button.Click += (sender, args) =>
        {
            request.Text = Locale.Text(value);
            request.SelectionStart = request.TextLength;
            request.Focus();
        };
        examples.Controls.Add(button);
    }

    private static Label SectionLabel(string title)
    {
        return new Label { Text = Locale.Text(title), AutoSize = true, Font = CleanerTheme.Semibold,
            Margin = new Padding(0, 0, 0, 7) };
    }

    private static string[] Words(string value)
    {
        var normalized = new StringBuilder(value.Length);
        foreach (char character in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            normalized.Append(char.ToLowerInvariant(character));
        }
        string text = Regex.Replace(normalized.ToString(), @"\bwi[\s-]*fi\b", "wifi");
        return Regex.Matches(text, @"[\p{L}\p{N}]+").Cast<Match>().Select(match => match.Value)
            .Where(word => word.Length >= 2 && !Common.Contains(word)).Distinct().ToArray();
    }

    private void RefreshResults()
    {
        string[] words = Words(request.Text);
        Tool[] matches = tools;
        if (words.Length > 0)
        {
            var scored = tools.Select(tool => new { Tool = tool, Score = tool.Score(words) })
                .OrderByDescending(result => result.Score).ToArray();
            int minimum = scored.Length == 0 ? 1 : Math.Max(1, (scored[0].Score + 1) / 2);
            matches = scored.Where(result => result.Score >= minimum).Select(result => result.Tool).ToArray();
        }
        ShowResults(matches);
        resultsTitle.Text = Locale.Text(words.Length == 0 ? "Tutte le funzioni" : "Funzioni suggerite");
        suggest.Enabled = !suggesting && request.Text.Trim().Length != 0;
    }

    private void ShowResults(Tool[] matches)
    {
        results.BeginUpdate();
        try
        {
            results.Items.Clear();
            results.Items.AddRange(matches);
            results.HorizontalExtent = matches.Length == 0 ? 0 :
                matches.Max(tool => TextRenderer.MeasureText(tool.Title, CleanerTheme.Semibold).Width) + CleanerTheme.Scale(57);
            if (matches.Length > 0) results.SelectedIndex = 0;
        }
        finally { results.EndUpdate(); }
        DescribeChoice();
    }

    private async Task SuggestAsync()
    {
        string question = request.Text;
        suggesting = true;
        suggest.Enabled = false;
        Status.Text = Locale.Text("Ollama sta cercando una funzione adatta…");
        Activity.SetActive(true);
        try
        {
            int index = await Task.Run(() => OllamaSuggestions.Pick(question.Trim(), tools));
            if (IsDisposed || request.Text != question) return;
            if (index >= 0)
            {
                ShowResults(new[] { tools[index] });
                resultsTitle.Text = Locale.Text("Funzione suggerita da Ollama");
            }
            Status.Text = index < 0 ? Locale.Text("Ollama non ha trovato una funzione adatta. Puoi usare la ricerca qui sopra.") : "";
        }
        catch (Exception error)
        {
            if (!(error is WebException || error is IOException || error is ArgumentException ||
                error is InvalidOperationException)) throw;
            if (!IsDisposed && request.Text == question)
                Status.Text = Locale.Text("Ollama non risponde. Avvialo e verifica che il modello qwen2.5:1.5b sia installato.");
        }
        finally
        {
            suggesting = false;
            if (!IsDisposed)
            {
                suggest.Enabled = request.Text.Trim().Length != 0;
                Activity.SetActive(false);
            }
        }
    }

    private void DescribeChoice()
    {
        var selected = results.SelectedItem as Tool;
        preview.Invalidate();
        open.Enabled = selected != null;
        open.AccessibleDescription = selected == null ? "" : selected.Title;
        recommendation.Text = selected == null ? Locale.Text("Non ho trovato una funzione adatta.") : selected.Title;
        explanation.Text = selected == null
            ? Locale.Text("Prova con un’altra richiesta, come «controlla i driver» o «recupera un file dal backup».")
            : selected.Description;
    }

    private void DrawFunction(object sender, DrawItemEventArgs args)
    {
        if (args.Index < 0 || args.Index >= results.Items.Count) return;
        bool selected = (args.State & DrawItemState.Selected) != 0;
        bool highContrast = SystemInformation.HighContrast;
        var fill = highContrast ? (selected ? SystemColors.Highlight : SystemColors.Window) : CleanerTheme.Surface;
        var text = selected && highContrast ? SystemColors.HighlightText : CleanerTheme.PaperText;
        using (var background = new SolidBrush(fill)) args.Graphics.FillRectangle(background, args.Bounds);
        var row = Rectangle.Inflate(args.Bounds, -CleanerTheme.Scale(4), -CleanerTheme.Scale(2));
        if (selected && !highContrast)
        {
            args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var shape = CleanerTheme.Rounded(row, CleanerTheme.Scale(7)))
            using (var tint = new SolidBrush(CleanerTheme.QuietSurface)) args.Graphics.FillPath(tint, shape);
        }
        var tool = (Tool)results.Items[args.Index];
        int size = CleanerTheme.Scale(28);
        CleanerButton.PaintIconBadge(args.Graphics, tool.Icon, new Rectangle(row.Left + CleanerTheme.Scale(6),
            row.Top + (row.Height - size) / 2, size, size));
        var bounds = Rectangle.FromLTRB(row.Left + CleanerTheme.Scale(43), row.Top, row.Right, row.Bottom);
        TextRenderer.DrawText(args.Graphics, results.Items[args.Index].ToString(),
            selected ? CleanerTheme.Semibold : CleanerTheme.Body, bounds, text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if ((args.State & DrawItemState.Focus) != 0)
            ControlPaint.DrawFocusRectangle(args.Graphics, Rectangle.Inflate(args.Bounds, -4, -2), text, fill);
    }

    private void OpenTool()
    {
        var selected = results.SelectedItem as Tool;
        if (selected == null) return;
        using (Form tool = selected.Create())
        {
            tool.StartPosition = FormStartPosition.CenterParent;
            tool.ShowInTaskbar = false;
            tool.ShowDialog(this);
        }
    }
}

