// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class SystemOverview : TableLayoutPanel
{
    private readonly Label title, powerHeading, powerLabel, networkLabel;
    private readonly Button backup, energy, performance;
    private readonly LiveGraph power, network;
    private readonly Timer timer = new Timer { Interval = 2000 };
    private Dictionary<string, long> previous = new Dictionary<string, long>();
    private TimeSpan previousTime;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private ulong lastIdle, lastTotal;
    private bool showingWatts;
    private bool checking;

    internal SystemOverview(Action openBackup, Action openEnergy, Action openPerformance)
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(12, 9, 12, 8);
        ColumnCount = 2;
        RowCount = 3;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        title = new Label { Text = Locale.Text("Lettura di alimentazione e rete…"), AutoSize = true,
            Font = CleanerTheme.FeatureTitle, Margin = new Padding(0, 0, 0, 5) };
        Controls.Add(title, 0, 0);
        SetColumnSpan(title, 2);
        SizeChanged += (sender, args) => title.MaximumSize = new Size(Math.Max(100, ClientSize.Width - Padding.Horizontal), 0);

        Label networkHeading;
        Controls.Add(ChartCard("Carico del processore", "%", false, out powerHeading, out powerLabel, out power), 0, 1);
        Controls.Add(ChartCard("Traffico di rete", "Mbit/s", true, out networkHeading, out networkLabel, out network), 1, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        backup = AddAction(actions, BackupWindow.ToolTitle, openBackup);
        energy = AddAction(actions, "Profili energetici", openEnergy);
        performance = AddAction(actions, "Prestazioni del PC", openPerformance);
        Controls.Add(actions, 0, 2);
        SetColumnSpan(actions, 2);

        timer.Tick += (sender, args) => RefreshStatus();
        VisibleChanged += (sender, args) =>
        {
            if (!Visible) { timer.Stop(); return; }
            timer.Start();
            RefreshStatus();
        };
        HandleCreated += (sender, args) =>
        {
            if (!Visible) return;
            timer.Start();
            RefreshStatus();
        };
        Disposed += (sender, args) => timer.Dispose();
    }

    private static Button AddAction(FlowLayoutPanel row, string label, Action click)
    {
        var button = new CleanerButton(label, singleLineLabel: true) { MinimumSize = new Size(78, 36) };
        CleanerTheme.StyleHomeAction(button);
        button.Click += (sender, args) => click();
        row.Controls.Add(button);
        return button;
    }

    private static Control ChartCard(string heading, string unit, bool twoLines, out Label headingLabel, out Label status, out LiveGraph graph)
    {
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            BackColor = CleanerTheme.Surface, Padding = new Padding(10, 7, 10, 6) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        headingLabel = new Label { Text = Locale.Text(heading) + " · " + unit, AutoSize = true, Font = CleanerTheme.Semibold };
        card.Controls.Add(headingLabel, 0, 0);
        var readings = new Label { AutoSize = true, Dock = DockStyle.Fill, MinimumSize = new Size(0, 29),
            ForeColor = CleanerTheme.Text, UseMnemonic = false };
        card.ClientSizeChanged += (sender, args) => readings.MaximumSize =
            new Size(Math.Max(60, card.ClientSize.Width - card.Padding.Horizontal - readings.Margin.Horizontal), 0);
        status = readings;
        card.Controls.Add(status, 0, 1);
        graph = new LiveGraph(twoLines) { Dock = DockStyle.Fill, AccessibleName = Locale.Text(heading) };
        card.Controls.Add(graph, 0, 2);
        return card;
    }

    private async void RefreshStatus()
    {
        if (!Visible || checking || IsDisposed || !IsHandleCreated) return;
        checking = true;
        Sample sample = null;
        try
        {
            sample = await Task.Run(() => ReadSample()).ConfigureAwait(false);
        }
        catch (Exception error) { Trace.TraceWarning("Service Desk status: {0}", error.Message); }
        try
        {
            if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() =>
            {
                checking = false;
                if (IsDisposed || !Visible) return;
                if (sample == null) title.Text = Locale.Text("Alimentazione e rete non disponibili al momento.");
                else ShowSample(sample);
            }));
        }
        catch (InvalidOperationException) { }
    }

    private Sample ReadSample()
    {
        var status = SystemInformation.PowerStatus;
        bool battery = status.PowerLineStatus == PowerLineStatus.Offline;
        float percent = status.BatteryLifePercent;
        var sample = new Sample { Battery = battery, Charge = percent < 0 || percent > 1 ? -1 : (int)Math.Round(percent * 100),
            Watts = battery ? LiveSystemStatus.DischargeWatts() : null };
        ulong idle, total;
        if (LiveSystemStatus.CpuTimes(out idle, out total))
        {
            if (lastTotal != 0 && total > lastTotal && idle >= lastIdle)
                sample.CpuLoad = Math.Min(100, Math.Max(0, 100 * (1 - (idle - lastIdle) / (double)(total - lastTotal))));
            lastIdle = idle;
            lastTotal = total;
        }
        var counters = new Dictionary<string, long>();
        var now = clock.Elapsed;
        double seconds = (now - previousTime).TotalSeconds;
        foreach (var adapter in LiveSystemStatus.ConnectedAdapters())
        {
            bool ethernet = LiveSystemStatus.IsEthernet(adapter);
            if (ethernet) sample.Wired = true;
            else sample.Wireless = true;
            try
            {
                var totals = adapter.GetIPStatistics();
                long bytes = totals.BytesReceived + totals.BytesSent;
                counters[adapter.Id] = bytes;
                long before;
                if (!previous.TryGetValue(adapter.Id, out before) || seconds <= 0 || seconds > 6 || bytes < before) continue;
                double rate = (bytes - before) * 8 / (seconds * 1000000);
                if (ethernet) sample.WiredRate = (sample.WiredRate ?? 0) + rate;
                else sample.WirelessRate = (sample.WirelessRate ?? 0) + rate;
            }
            catch (NetworkInformationException) { }
        }
        previous = counters;
        previousTime = now;
        return sample;
    }

    private void ShowSample(Sample sample)
    {
        title.Text = sample.Battery ? (sample.Charge < 0 ? Locale.Text("A batteria · scegli un profilo per l’autonomia") :
            string.Format(Locale.Text("Batteria al {0}% · scegli un profilo per l’autonomia"), sample.Charge)) : sample.Wired
            ? Locale.Text("Ethernet e alimentatore · più prestazioni con il profilo Adattivo") :
              Locale.Text("Alimentatore · prestazioni regolate in base al carico nel profilo Adattivo");
        Button first = sample.Battery ? energy : sample.Wired ? performance : backup;
        if (first.Parent.Controls.GetChildIndex(first) != 0) first.Parent.Controls.SetChildIndex(first, 0);
        powerLabel.Text = sample.Watts.HasValue ? sample.Watts.Value.ToString("0.0") + " W" : sample.Battery
            ? Locale.Text("Misura in watt non disponibile su questo PC") : Locale.Text("Alimentazione esterna");
        if (!sample.Watts.HasValue && sample.CpuLoad.HasValue)
            powerLabel.Text = sample.CpuLoad.Value.ToString("0") + "% · " + powerLabel.Text;
        networkLabel.Text = "━ Ethernet " + Rate(sample.Wired, sample.WiredRate) + "   ·   ┄ Wi-Fi " + Rate(sample.Wireless, sample.WirelessRate);
        if (sample.WiredRate.HasValue && sample.WirelessRate.HasValue)
            networkLabel.Text += Environment.NewLine + string.Format(Locale.Text("Traffico totale osservato: {0:0.00} Mbit/s"),
                sample.WiredRate.Value + sample.WirelessRate.Value);
        if (showingWatts != sample.Watts.HasValue)
        {
            showingWatts = sample.Watts.HasValue;
            powerHeading.Text = showingWatts ? Locale.Text("Consumo della batteria") + " · W" : Locale.Text("Carico del processore") + " · %";
            power.AccessibleName = powerHeading.Text;
            power.Reset();
        }
        power.Add(sample.Watts ?? sample.CpuLoad, null, showingWatts ? 1 : 100);
        network.Add(sample.WiredRate, sample.WirelessRate);
    }

    private static string Rate(bool connected, double? value)
    {
        return !connected ? Locale.Text("scollegato") : value.HasValue
            ? value.Value.ToString("0.00", CultureInfo.CurrentCulture) + " Mbit/s" : "…";
    }

    private sealed class Sample
    {
        internal bool Battery, Wired, Wireless;
        internal int Charge;
        internal double? Watts, CpuLoad, WiredRate, WirelessRate;
    }

    private sealed class LiveGraph : Control
    {
        private readonly bool twoLines;
        private readonly Queue<Tuple<double?, double?>> values = new Queue<Tuple<double?, double?>>();
        private double minimumCeiling = 1;

        internal LiveGraph(bool twoLines)
        {
            this.twoLines = twoLines;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal void Reset() { values.Clear(); }

        internal void Add(double? first, double? second, double minimum = 1)
        {
            minimumCeiling = minimum;
            if (values.Count == 32) values.Dequeue();
            values.Enqueue(Tuple.Create(first, second));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 50 || Height < 24) return;
            var all = values.ToArray();
            if (!all.Any(pair => pair.Item1.HasValue || pair.Item2.HasValue)) return;
            double ceiling = Math.Max(minimumCeiling, all.Select(pair => Math.Max(pair.Item1 ?? 0, pair.Item2 ?? 0)).DefaultIfEmpty().Max());
            int left = CleanerTheme.Scale(39), right = Width - 3, top = 5, bottom = Height - 7;
            using (var grid = new Pen(CleanerTheme.Blend(CleanerTheme.Line, CleanerTheme.Surface, 0.6f)))
                for (int line = 0; line < 3; line++)
                {
                    int y = top + (bottom - top) * line / 2;
                    e.Graphics.DrawLine(grid, left, y, right, y);
                }
            TextRenderer.DrawText(e.Graphics, ceiling.ToString("0.#"), CleanerTheme.Small, new Point(2, 0), CleanerTheme.Text);
            TextRenderer.DrawText(e.Graphics, "0", CleanerTheme.Small, new Point(2, Math.Max(0, bottom - CleanerTheme.Small.Height)), CleanerTheme.Text);
            using (var primary = new Pen(CleanerTheme.Accent, 2f)) Draw(e.Graphics, all.Select(pair => pair.Item1), primary, left, right, top, bottom, ceiling);
            if (twoLines)
                using (var wireless = new Pen(CleanerTheme.Text, 1.8f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                    Draw(e.Graphics, all.Select(pair => pair.Item2), wireless, left, right, top, bottom, ceiling);
        }

        private static void Draw(Graphics graphics, IEnumerable<double?> series, Pen pen, int left, int right, int top, int bottom, double ceiling)
        {
            PointF? last = null;
            int i = 0;
            foreach (double? value in series)
            {
                float x = left + (right - left) * i++ / 31f;
                if (!value.HasValue) { last = null; continue; }
                var point = new PointF(x, (float)(bottom - (bottom - top) * value.Value / ceiling));
                if (last.HasValue) graphics.DrawLine(pen, last.Value, point);
                last = point;
            }
        }
    }
}
