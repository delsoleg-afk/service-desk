// SPDX-License-Identifier: MPL-2.0

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

internal static class InfoAziBrand
{
    internal const string Website = "https://www.infoazi.net/";
    internal const string SmartphoneDownload = Website + "service-smartphone.html#download";
    internal const string ProductName = "Service Desk";
    internal const string MarkLabel = "Logo Service Desk";
    internal static readonly string ProductVersion = typeof(InfoAziBrand).Assembly.GetName().Version.ToString(3);

    internal static Control Heading(string title, string subtitle = null, string notice = null, bool showPublisher = false)
    {
        var heading = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 4), ColumnCount = showPublisher ? 3 : 2, RowCount = 1
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var logo = new LogoBadge
        {
            AccessibleName = Locale.Text(MarkLabel), Size = new Size(showPublisher ? 78 : 66, showPublisher ? 78 : 66),
            SizeMode = PictureBoxSizeMode.Zoom, Padding = new Padding(0), Margin = new Padding(0, 0, 14, 0),
            Anchor = AnchorStyles.Left,
            BackColor = CleanerTheme.Paper
        };
        LoadMark(logo, "ServiceDesk.Mark.png");
        heading.Controls.Add(logo, 0, 0);
        PictureBox publisher = null;
        if (showPublisher)
        {
            publisher = new PictureBox { Size = new Size(178, 57), AccessibleName = Locale.Text("Logo InfoAzi"),
                SizeMode = PictureBoxSizeMode.Zoom, Anchor = AnchorStyles.Right, Margin = new Padding(12, 0, 2, 0) };
            LoadMark(publisher, "InfoAzi.Publisher.png");
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            heading.Controls.Add(publisher, 2, 0);
        }
        var name = new Label
        {
            Text = title, AutoSize = true, Font = showPublisher ? CleanerTheme.ProductHeading : CleanerTheme.Heading,
            ForeColor = CleanerTheme.Text, Margin = new Padding(0, 1, 0, 5), Anchor = AnchorStyles.Left
        };
        Label subheading = Subheading(subtitle, CleanerTheme.Muted);
        Label status = Subheading(notice, CleanerTheme.Accent);
        if (subheading == null && status == null) heading.Controls.Add(name, 1, 0);
        else
        {
            var titles = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0), Padding = new Padding(0) };
            titles.Controls.Add(name);
            if (subheading != null) titles.Controls.Add(subheading);
            if (status != null) titles.Controls.Add(status);
            heading.Controls.Add(titles, 1, 0);
        }
        heading.SizeChanged += (sender, args) =>
        {
            int publisherWidth = publisher == null ? 0 : publisher.Width + publisher.Margin.Horizontal;
            int textWidth = Math.Max(70, heading.ClientSize.Width - logo.Width - logo.Margin.Horizontal - publisherWidth - 4);
            name.MaximumSize = new Size(textWidth, 0);
            if (subheading != null) subheading.MaximumSize = name.MaximumSize;
            if (status != null) status.MaximumSize = name.MaximumSize;
        };
        return heading;
    }

    private static void LoadMark(PictureBox picture, string resourceName)
    {
        using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
        using (Image source = Image.FromStream(resource))
            picture.Image = new Bitmap(source);
        picture.Disposed += (sender, args) => picture.Image.Dispose();
    }

    internal static void LoadAssistant(PictureBox picture) { LoadMark(picture, "InfoAzi.Assistant.png"); }

    internal static Image AssistantIcon()
    {
        using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("InfoAzi.Assistant.png"))
        using (Image source = Image.FromStream(resource))
            return new Bitmap(source, CleanerTheme.Scale(21), CleanerTheme.Scale(32));
    }

    private static Label Subheading(string text, Color color)
    {
        return string.IsNullOrEmpty(text) ? null : new Label
        {
            Text = text, ForeColor = color, Font = CleanerTheme.Semibold,
            AutoSize = true, Margin = new Padding(1, 0, 0, 3)
        };
    }

    private sealed class LogoBadge : PictureBox
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? CleanerTheme.Window : Parent.BackColor);
            if (Width < 3 || Height < 3) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var badge = CleanerTheme.Rounded(new RectangleF(0, 0, Width, Height), 8))
            using (var fill = new SolidBrush(CleanerTheme.Paper))
                e.Graphics.FillPath(fill, badge);
        }
    }

    internal static LinkLabel Credits()
    {
        string version = Locale.Text("Versione") + " " + ProductVersion;
        var credits = new LinkLabel
        {
            Text = Locale.Text("infoazi.net · Sviluppato da Beppe Del Sole") + " · " + version,
            AutoSize = true, Font = CleanerTheme.Small,
            ForeColor = CleanerTheme.Muted, Margin = new Padding(0, 9, 0, 0),
            LinkColor = CleanerTheme.Accent, ActiveLinkColor = CleanerTheme.Text,
            TabStop = true, AccessibleName = Locale.Text("Sito InfoAzi. Sviluppato da Beppe Del Sole.") + " " + version
        };
        credits.Links.Clear();
        credits.Links.Add(0, "infoazi.net".Length, Website);
        credits.LinkClicked += (sender, args) =>
        {
            try { using (Process.Start(new ProcessStartInfo(Website) { UseShellExecute = true })) { } }
            catch (Win32Exception)
            {
                MessageBox.Show(credits.FindForm(), Locale.Text("Apri https://www.infoazi.net nel browser."),
                    Locale.Text("Sito InfoAzi"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
        return credits;
    }

    internal sealed class SmartphoneWindow : Form
    {
        internal SmartphoneWindow()
        {
            Text = "Service Smartphone";
            CleanerTheme.Apply(this);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(438, 453);
            MinimumSize = new Size(390, 390);
            var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Padding = new Padding(18, 15, 18, 15) };
            layout.Controls.Add(new Label { Text = Text, Font = CleanerTheme.Heading, AutoSize = true, ForeColor = CleanerTheme.Text });
            var caption = new Label { Text = Locale.Text("Inquadra il codice con la fotocamera del telefono per scaricare la beta Android."),
                AutoSize = true, MaximumSize = new Size(CleanerTheme.Scale(358), 0), ForeColor = CleanerTheme.Muted, Margin = new Padding(3, 5, 0, 11) };
            layout.Controls.Add(caption);
            var qr = new PictureBox { AccessibleName = Locale.Text("Codice QR per scaricare Service Smartphone"),
                Size = new Size(242, 242), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White,
                Margin = new Padding(3, 0, 0, 12) };
            LoadMark(qr, "InfoAzi.SmartphoneQr.png");
            layout.Controls.Add(qr);
            var open = new CleanerButton("Apri la pagina di download", true, CleanerIcon.Download);
            open.Click += (sender, args) =>
            {
                try { using (Process.Start(new ProcessStartInfo(SmartphoneDownload) { UseShellExecute = true })) { } }
                catch (Win32Exception)
                {
                    MessageBox.Show(this, SmartphoneDownload, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            var actions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
                Margin = new Padding(3, 0, 0, 0), Padding = new Padding(0) };
            actions.Controls.Add(open);
            var close = new CleanerButton("Chiudi") { DialogResult = DialogResult.Cancel };
            actions.Controls.Add(close);
            layout.Controls.Add(actions);
            CancelButton = close;
            Controls.Add(layout);
        }
    }
}
