using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using PDFtoImage.Exceptions;
using PDFtoImage.WebConverter.Models;
using SkiaSharp;
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.WebConverter.Pages
{
    public partial class Index : IAsyncDisposable
    {
        [Inject] private ILogger<Index> Logger { get; set; } = default!;
        private const long MaxAllowedSize = 250_000_000;
        private const string PageCountUnavailable = "Page count and dimensions are unavailable. You can still try converting the selected page.";
        private RenderRequest Model { get; set; } = new();
        private EditContext form = default!;
        private CodeSample Sample => new(Model);
        private ElementReference host, preview, previewTitle;
        private IJSObjectReference? module;
        private CancellationTokenSource? fileRead;
        private int? pageCount;
        private SizeF? pageSize;
        private string? metadataWarning, error, status, copyStatus;
        private bool reading, rendering, showPassword, showResult;
        private ImageResult? result;

        private sealed record ImageResult(string Url, string Name, string Description, bool Shareable);

        protected override void OnInitialized() => BindForm();

        private void BindForm()
        {
            form = new EditContext(Model);
            // Refresh the combined example when a field in the advanced component changes.
            form.OnFieldChanged += (_, _) =>
            {
                copyStatus = null;
                StateHasChanged();
            };
        }

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            try
            {
                if (firstRender)
                {
                    module = await JS.InvokeAsync<IJSObjectReference>("import", "./conversion.js");
                    await module.InvokeVoidAsync("connect", host);
                }

                if (showResult && result != null)
                {
                    showResult = false;
                    await module!.InvokeVoidAsync("reveal", preview, previewTitle);
                }
            }
            catch (JSException ex)
            {
                Logger.LogWarning(ex, "Failed to initialize the converter or show the preview.");
                error = firstRender ? "Could not load the converter. Reload the page." : "Preview unavailable. You can still download the image.";
                StateHasChanged();
            }
        }

        private static string Expanded(bool open) => open ? "true" : "false";

        private void TogglePassword() => showPassword = !showPassword;

        private void ClearResult()
        {
            result = null;
            showResult = false;
            status = null;
            error = null;
            try
            {
                if (module is IJSInProcessObjectReference js)
                    js.InvokeVoid("clearImage");
            }
            catch (JSException ex)
            {
                Logger.LogWarning(ex, "Could not release the previous preview.");
            }
        }

        private void Reset()
        {
            fileRead?.Cancel();
            Model.Dispose();
            Model = new();
            BindForm();
            reading = rendering = showPassword = false;
            pageCount = null;
            pageSize = null;
            metadataWarning = copyStatus = null;
            ClearResult();
        }

        private async Task SelectFile(InputFileChangeEventArgs selection)
        {
            fileRead?.Cancel();
            using var pending = new CancellationTokenSource();
            fileRead = pending;
            var token = pending.Token;
            ClearResult();
            rendering = false;
            Model.Input?.Dispose();
            Model.Input = null;
            if (Model.File != null)
            {
                Model.Password = null;
                showPassword = false;
            }
            Model.File = selection.File;
            Model.Page = 1;
            pageCount = null;
            pageSize = null;
            metadataWarning = copyStatus = null;
            reading = true;

            var input = new MemoryStream();
            try
            {
                await using var source = selection.File.OpenReadStream(MaxAllowedSize, token);
                input.Capacity = (int)selection.File.Size;
                await source.CopyToAsync(input, token);
                token.ThrowIfCancellationRequested();
                Model.Input = input;
                ReadMetadata();
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                // A newer selection or reset owns the form now.
            }
            catch (Exception)
            {
                error = selection.File.Size > MaxAllowedSize
                    ? "This file exceeds 250 MB. Choose a smaller PDF."
                    : "Could not read the file. Please select it again.";
            }
            finally
            {
                if (Model.Input != input)
                    input.Dispose();
                if (fileRead == pending)
                {
                    reading = false;
                    fileRead = null;
                }
            }
        }

        private string? Password => string.IsNullOrEmpty(Model.Password) ? null : Model.Password;

        private void ReadMetadata()
        {
            if (Model.Input == null)
                return;

            pageCount = null;
            pageSize = null;
            metadataWarning = error = null;
            try
            {
                Model.Input.Position = 0;
                var count = Conversion.GetPageCount(Model.Input, leaveOpen: true, password: Password);
                if (count > 0)
                    pageCount = count;
                else
                    metadataWarning = PageCountUnavailable;
            }
            catch (PdfPasswordProtectedException)
            {
                showPassword = true;
                metadataWarning = "Enter or check the PDF password to read page details.";
            }
            catch (Exception)
            {
                metadataWarning = PageCountUnavailable;
            }
            ReadPageSize();
        }

        private void ReadPageSize()
        {
            pageSize = null;
            try
            {
                if (Model.Input == null || pageCount == null)
                    return;

                metadataWarning = null;
                if (Model.Page < 1 || Model.Page > pageCount)
                    return;

                Model.Input.Position = 0;
                pageSize = Conversion.GetPageSize(Model.Input, Model.PageIndex, leaveOpen: true, password: Password);
            }
            catch (Exception)
            {
                metadataWarning = $"Dimensions for page {Model.Page} are unavailable. You can still try converting this page.";
            }
            finally
            {
                if (!Model.UseBounds)
                {
                    Model.BoundsWidth = pageSize?.Width ?? 1000;
                    Model.BoundsHeight = pageSize?.Height ?? 1000;
                }
            }
        }

        private async Task InvalidSubmit(EditContext context)
        {
            if (module == null)
                return;

            try
            {
                await module.InvokeVoidAsync("showInvalidField", host);
            }
            catch (JSException ex)
            {
                Logger.LogWarning(ex, "Could not focus the invalid field.");
            }
        }

        private async Task Submit()
        {
            if (rendering || reading || Model.Input == null || module == null)
                return;

            if (Model.Page > pageCount)
            {
                error = $"Choose a page from 1 to {pageCount}.";
                return;
            }

            ClearResult();
            rendering = true;
            var page = Model.Page;
            var format = Model.Extension.ToUpperInvariant();
            status = $"Converting page {page}.";
            var input = Model.Input;
            try
            {
                // Give the browser time to present the status before synchronous WASM rendering.
                await module.InvokeVoidAsync("nextPaint");
                if (input != Model.Input)
                    return;

                input.Position = 0;
                using var output = new MemoryStream();
                string description;
                using (var bitmap = Conversion.ToImage(input, Model.PageIndex, leaveOpen: true,
                    password: Password, options: Model.Options))
                {
                    if (!bitmap.Encode(output, Model.Format, Model.EncodingQuality))
                        throw new InvalidOperationException("Could not encode the image. Try a different format or a smaller size.");

                    description = $"Page {page} · {format} · {bitmap.Width} × {bitmap.Height} px";
                }

                output.Position = 0;
                using var stream = new DotNetStreamReference(output, leaveOpen: true);
                var name = $"{Model.File!.Name}.{Model.Extension}";
                var url = await module.InvokeAsync<string?>("setImage", stream, name, Model.MimeType);
                if (input != Model.Input || url == null)
                    return;

                var shareable = await module.InvokeAsync<bool>("canShare");
                if (input != Model.Input)
                    return;

                result = new ImageResult(url, name, description, shareable);
                status = $"Conversion complete. {description}. Download available.";
                showResult = true;
            }
            catch (Exception ex)
            {
                if (input != Model.Input)
                    return;
                status = null;
                var message = ex switch
                {
                    PdfPageNotFoundException => $"{ex.Message} Try another page.",
                    PdfPasswordProtectedException => "Enter or check the PDF password and try again.",
                    JSException => "Could not prepare the image for preview. Try a smaller output size.",
                    _ => ex.Message
                };
                error = $"Could not convert page {page} to {format} ({ex.GetType().Name}). {message}";
                if (ex is PdfPasswordProtectedException)
                    showPassword = true;
            }
            finally
            {
                if (input == Model.Input)
                    rendering = false;
            }
        }

        private async Task ShareImage()
        {
            try
            {
                await module!.InvokeVoidAsync("share");
            }
            catch (JSException)
            {
                error = "Could not share the image. Download it instead.";
            }
        }

        private async Task CopyCode()
        {
            try
            {
                await JS.InvokeVoidAsync("navigator.clipboard.writeText", Sample.Full());
                copyStatus = "Copied.";
            }
            catch (JSException)
            {
                copyStatus = "Select the code above to copy it manually.";
            }
        }

        public async ValueTask DisposeAsync()
        {
            fileRead?.Cancel();
            Model.Dispose();
            Model.Input = null;
            if (module != null)
            {
                try
                {
                    await module.InvokeVoidAsync("disconnect");
                }
                catch (JSException ex)
                {
                    Logger.LogWarning(ex, "Could not disconnect the converter.");
                }
                await module.DisposeAsync();
            }
        }
    }
}
