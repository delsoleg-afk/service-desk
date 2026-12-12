// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

internal abstract class WindowsToolWindow : Form
{
    protected readonly TableLayoutPanel LayoutPanel;
    protected readonly FlowLayoutPanel Commands;
    protected readonly FlowLayoutPanel FooterActions;
    protected readonly Label Status;
    protected readonly OperationProgressBar Activity;
    private Func<int> preferredBodyHeight;

    protected WindowsToolWindow(string title, string description)
    {
        Text = Locale.Text(title);
        CleanerTheme.Apply(this);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1040, 675);
        MinimumSize = new Size(700, 490);

        LayoutPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(22, 20, 22, 15),
            ColumnCount = 1,
            RowCount = 8
        };
        LayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        LayoutPanel.ControlAdded += (sender, args) => CleanerTheme.StyleData(args.Control);
        LayoutPanel.Controls.Add(InfoAziBrand.Heading(Text), 0, 0);
        var intro = new Label
        {
            Text = description,
            AutoSize = true,
            Visible = !string.IsNullOrWhiteSpace(description),
            ForeColor = CleanerTheme.Muted,
            Margin = new Padding(0, 7, 0, 12)
        };
        LayoutPanel.Controls.Add(intro, 0, 1);

        Commands = new FlowLayoutPanel
        {
            AutoSize = true,
            Visible = false,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 8)
        };
        Commands.ControlAdded += (sender, args) => Commands.Visible = true;
        LayoutPanel.Controls.Add(Commands, 0, 2);
        Status = new Label
        {
            AutoSize = true,
            Visible = false,
            ForeColor = CleanerTheme.Muted,
            Margin = new Padding(0, 10, 0, 0)
        };
        LayoutPanel.Controls.Add(Status, 0, 4);
        Status.TextChanged += (sender, args) => Status.Visible = !string.IsNullOrWhiteSpace(Status.Text);
        Activity = new OperationProgressBar();
        LayoutPanel.Controls.Add(Activity, 0, 5);
        FooterActions = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0)
        };
        LayoutPanel.Controls.Add(FooterActions, 0, 6);
        LayoutPanel.Controls.Add(InfoAziBrand.Credits(), 0, 7);
        LayoutPanel.SizeChanged += (sender, args) =>
        {
            var wrap = new Size(Math.Max(100, LayoutPanel.ClientSize.Width - LayoutPanel.Padding.Horizontal), 0);
            intro.MaximumSize = Status.MaximumSize = wrap;
        };
        Controls.Add(LayoutPanel);
    }

    protected Button AddButton(string title, EventHandler action, bool primary = false)
    {
        return AddAction(Commands, title, action, primary);
    }

    protected Button AddFooterButton(string title, EventHandler action, bool primary = false)
    {
        if (FooterActions.Controls.Count == 0)
            FooterActions.Margin = new Padding(0, 10, 0, 0);
        return AddAction(FooterActions, title, action, primary);
    }

    protected static Button AddAction(FlowLayoutPanel panel, string title, EventHandler action, bool primary = false)
    {
        var button = new CleanerButton(title, primary);
        if (primary)
        {
            CleanerTheme.StyleHomeAction(button, primary: true);
            button.Font = CleanerTheme.Semibold;
        }
        button.Click += action;
        panel.Controls.Add(button);
        return button;
    }

    protected override void OnLoad(EventArgs e)
    {
        if (StartPosition != FormStartPosition.Manual)
        {
            Rectangle work = Screen.FromControl(Owner ?? this).WorkingArea;
            Size available = new Size(Math.Max(1, work.Width - 22), Math.Max(1, work.Height - 22));
            MinimumSize = FitSize(MinimumSize, available);
            Size = FitSize(Size, available);
            if (preferredBodyHeight != null)
            {
                PerformLayout();
                LayoutPanel.PerformLayout();
                int height = Math.Min(available.Height, Height - LayoutPanel.GetRowHeights()[3] + preferredBodyHeight());
                MinimumSize = new Size(MinimumSize.Width, Math.Min(MinimumSize.Height, height));
                Height = height;
            }
            Location = new Point(Math.Max(work.Left, Math.Min(Left, work.Right - Width)),
                Math.Max(work.Top, Math.Min(Top, work.Bottom - Height)));
        }
        base.OnLoad(e);
    }

    protected void FitBodyToContent(Func<int> height)
    {
        preferredBodyHeight = height;
    }

    protected static void WrapPath(TextBox field)
    {
        field.Multiline = true;
        field.WordWrap = true;
        field.ScrollBars = ScrollBars.Vertical;
        EventHandler fit = (sender, args) =>
        {
            int width = Math.Max(30, field.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 8);
            int pixels = TextRenderer.MeasureText(field.Text, field.Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            int rows = Math.Max(1, Math.Min(3, (pixels + width - 1) / width));
            int height = rows * field.Font.Height + CleanerTheme.Scale(7);
            if (field.MinimumSize.Height == height) return;
            field.MinimumSize = new Size(0, height);
            field.Height = height;
        };
        field.SizeChanged += fit;
        field.TextChanged += fit;
        fit(null, EventArgs.Empty);
    }

    internal static Size FitSize(Size requested, Size available)
    {
        return new Size(Math.Min(requested.Width, available.Width), Math.Min(requested.Height, available.Height));
    }

    protected internal static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return string.Format("{0:0.##} {1}", value, units[unit]);
    }
}

internal sealed class OperationProgressBar : ProgressBar
{
    private static readonly Regex ReportedPercentage = new Regex(@"(?:^|\s)(\d{1,3}(?:[.,]\d+)?)%\s*$",
        RegexOptions.CultureInvariant);
    private int operations;
    private int generation;
    private bool running;

    internal OperationProgressBar()
    {
        Dock = DockStyle.Top;
        Height = 14;
        Margin = new Padding(0, 7, 0, 0);
        Visible = false;
        AccessibleName = Locale.Text("Avanzamento dell’operazione");
    }

    internal void SetActive(bool active)
    {
        if (IsDisposed || running == active) return;
        running = active;
        generation++;
        if (active)
        {
            Style = ProgressBarStyle.Marquee;
            MarqueeAnimationSpeed = 28;
            Visible = true;
        }
        else
        {
            MarqueeAnimationSpeed = 0;
            Visible = false;
        }
    }

    internal IDisposable Begin()
    {
        if (++operations == 1) SetActive(true);
        return new Operation(this);
    }

    internal void Report(int completed, int total)
    {
        if (IsDisposed || !running) return;
        if (total <= 0)
        {
            if (Style != ProgressBarStyle.Marquee)
            {
                Style = ProgressBarStyle.Marquee;
                MarqueeAnimationSpeed = 28;
            }
            return;
        }
        Style = ProgressBarStyle.Blocks;
        Value = (int)(100L * Math.Min(Math.Max(0, completed), total) / total);
    }

    internal void ReportPercentage(int percentage)
    {
        Report(percentage, percentage < 0 ? 0 : 100);
    }

    internal Action<int, int> CreateCounter()
    {
        int current = generation;
        var context = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        return (completed, total) => context.Post(ignored =>
        {
            if (generation == current) Report(completed, total);
        }, null);
    }

    internal static int ReadPercentage(string text)
    {
        var match = ReportedPercentage.Match(text ?? "");
        double value;
        return match.Success && double.TryParse(match.Groups[1].Value.Replace(',', '.'),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 100
            ? (int)value : -1;
    }

    private sealed class Operation : IDisposable
    {
        private OperationProgressBar owner;

        internal Operation(OperationProgressBar owner) { this.owner = owner; }

        public void Dispose()
        {
            if (owner == null) return;
            if (--owner.operations == 0) owner.SetActive(false);
            owner = null;
        }
    }
}
