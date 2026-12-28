[PDFtoImage](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Overview) / Windows Forms · [RenderOptions](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.RenderOptions)

# Build a PDF viewer in the Windows Forms designer

Use Windows, the .NET 11 SDK and Visual Studio with the .NET desktop development workload. This small viewer keeps one trusted PDF in memory. It renders a preview at 120 DPI and exports the selected page at 300 DPI.

```powershell
dotnet new winforms -n PdfViewer
cd PdfViewer
dotnet add package PDFtoImage --version 6.1.0
```

Open `PdfViewer.csproj`. Keep `Program.cs` and its `[STAThread] Main` unchanged. It already calls `Application.Run(new Form1())`. Close the designer before replacing both files below. If you chose another project name, match the namespace in both files to the one in `Program.cs`.

## Replace `Form1.cs`

```csharp
using PDFtoImage;

namespace PdfViewer;

public partial class Form1 : Form
{
    private byte[]? pdf;
    private int page;
    private int count;

    public Form1()
    {
        InitializeComponent();
    }

    private void OpenPdf(object? sender, EventArgs e)
    {
        using var dialog = new OpenFileDialog { Filter = "PDF files|*.pdf" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var bytes = File.ReadAllBytes(dialog.FileName);
            ShowPage(bytes, 0, Conversion.GetPageCount(bytes));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    private void Navigate(object? sender, EventArgs e)
    {
        if (pdf is null) return;
        try { ShowPage(pdf, page + (sender == next ? 1 : -1), count); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    private void ShowPage(byte[] bytes, int index, int total)
    {
        using var png = new MemoryStream();
        Conversion.SavePng(png, bytes, page: index, options: new RenderOptions(Dpi: 120));
        png.Position = 0;
        using var decoded = Image.FromStream(png);
        var old = preview.Image;
        preview.Image = new Bitmap(decoded);
        old?.Dispose();

        pdf = bytes;
        page = index;
        count = total;
        position.Text = $"{page + 1} / {count}";
        previous.Enabled = page > 0;
        next.Enabled = page + 1 < count;
        export.Enabled = true;
    }

    private void SavePage(object? sender, EventArgs e)
    {
        if (pdf is null) return;
        using var dialog = new SaveFileDialog
        {
            Filter = "PNG image|*.png", FileName = $"page-{page + 1}.png"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { Conversion.SavePng(dialog.FileName, pdf, page: page); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        preview.Image?.Dispose();
        base.OnFormClosed(e);
    }
}
```

## Replace `Form1.Designer.cs`

<details>
<summary>Show the complete designer file</summary>

```csharp
namespace PdfViewer;

partial class Form1
{
    private System.ComponentModel.IContainer components = null;

    protected override void Dispose(bool disposing)
    {
        if (disposing) components?.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        open = new Button();
        previous = new Button();
        next = new Button();
        export = new Button();
        position = new Label();
        preview = new PictureBox();
        ((System.ComponentModel.ISupportInitialize)preview).BeginInit();
        SuspendLayout();

        open.Location = new Point(12, 12);
        open.Name = "open";
        open.Size = new Size(100, 32);
        open.Text = "Open PDF";
        open.Click += OpenPdf;

        previous.Enabled = false;
        previous.Location = new Point(124, 12);
        previous.Name = "previous";
        previous.Size = new Size(90, 32);
        previous.Text = "Previous";
        previous.Click += Navigate;

        position.Location = new Point(220, 12);
        position.Name = "position";
        position.Size = new Size(100, 32);
        position.Text = "No page";
        position.TextAlign = ContentAlignment.MiddleCenter;

        next.Enabled = false;
        next.Location = new Point(326, 12);
        next.Name = "next";
        next.Size = new Size(90, 32);
        next.Text = "Next";
        next.Click += Navigate;

        export.Enabled = false;
        export.Location = new Point(428, 12);
        export.Name = "export";
        export.Size = new Size(106, 32);
        export.Text = "Export PNG";
        export.Click += SavePage;

        preview.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        preview.BackColor = Color.SlateGray;
        preview.Location = new Point(12, 56);
        preview.Name = "preview";
        preview.Size = new Size(696, 492);
        preview.SizeMode = PictureBoxSizeMode.Zoom;
        preview.TabStop = false;

        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(720, 560);
        Controls.Add(open);
        Controls.Add(previous);
        Controls.Add(position);
        Controls.Add(next);
        Controls.Add(export);
        Controls.Add(preview);
        MinimumSize = new Size(580, 280);
        Name = "Form1";
        Text = "PDF preview";
        ((System.ComponentModel.ISupportInitialize)preview).EndInit();
        ResumeLayout(false);
    }

    private Button open;
    private Button previous;
    private Button next;
    private Button export;
    private Label position;
    private PictureBox preview;
}
```

</details>

## Check the designer and run

Build the project. Right-click `Form1.cs` and choose **View Designer**. The four buttons, page label and gray preview area should appear before any PDF is loaded. Resize the form to check the preview's anchors.

Run `dotnet run`, open a two-page file, select **Next** and export. The image should show page two. The viewer copies the decoded bitmap so the temporary stream can close immediately. It disposes the previous image when navigating. Large documents may briefly block this synchronous UI.
