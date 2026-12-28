[PDFtoImage](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Overview) / Unity · [Conversion API](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Conversion)

# Put a PDF manual on a Unity canvas

Use Unity 6 and a small PDF containing several pages. The [Unity package](https://github.com/sungaila/PDFtoImage/tree/master/etc/UnityPackage) includes the managed and native dependencies. Unity calls the component's `Start` coroutine when the scene starts, so there is no application `Main` to replace.

## Create the scene

1. In Unity Hub create a **2D** project called `ManualViewer`. In the editor open **Window → Package Management → Package Manager**.
2. Select **+ → Install package from git URL** and paste `https://github.com/sungaila/PDFtoImage.git?path=etc/UnityPackage#v6.1.0`. Install Git first if Unity cannot resolve the package.
3. Create `Assets/StreamingAssets` and copy the PDF to `Assets/StreamingAssets/manual.pdf`. Keep the spelling and case.
4. Choose **GameObject → UI → Raw Image**. Unity creates a Canvas if needed. Set the Raw Image's Rect Transform to stretch in both directions inside the canvas.
5. Create the following script and attach it to the **Raw Image**.

## Create `Assets/Scripts/PdfPreview.cs`

```csharp
using System.Collections;
using System.IO;
using PDFtoImage;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

[RequireComponent(typeof(RawImage))]
public class PdfPreview : MonoBehaviour
{
    private byte[] pdf;
    private Texture2D texture;
    private int page, count;

    private IEnumerator Start()
    {
        string path = Application.streamingAssetsPath + "/manual.pdf";
        string url = path.Contains("://") ? path : new System.Uri(path).AbsoluteUri;
        using var request = UnityWebRequest.Get(url);
        yield return request.SendWebRequest();
        if (request.result != UnityWebRequest.Result.Success)
        {
            Debug.LogError(request.error);
            yield break;
        }

        pdf = request.downloadHandler.data;
        count = Conversion.GetPageCount(pdf);
        ShowPage(0);
    }

    public void Next() => ShowPage(page + 1);
    public void Previous() => ShowPage(page - 1);

    private void ShowPage(int index)
    {
        if (index < 0 || index >= count) return;
        using var png = new MemoryStream();
        Conversion.SavePng(png, pdf, page: index,
            options: new RenderOptions(Width: 1024, WithAspectRatio: true));

        if (texture == null) texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!texture.LoadImage(png.ToArray())) return;
        var image = GetComponent<RawImage>();
        image.texture = texture;
        var fit = GetComponent<AspectRatioFitter>();
        if (fit == null) fit = gameObject.AddComponent<AspectRatioFitter>();
        fit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        fit.aspectRatio = (float)texture.width / texture.height;
        page = index;
    }

    private void OnDestroy()
    {
        if (texture != null) Destroy(texture);
    }
}
```

## Wire up navigation

Add two UI buttons as siblings of the Raw Image. In each button's **On Click** list add an entry, drag the Raw Image object into the target slot and select **PdfPreview → Previous** or **PdfPreview → Next**. Keep the buttons last in the Canvas hierarchy so they appear over the page.

Enter Play mode. Page one should fit inside the canvas. Check both buttons at the first and last pages. The script reuses a single texture and releases it on destruction.

`UnityWebRequest` can also read Android's packaged StreamingAssets. The coroutine waits for the file without blocking the main loop, but rendering still happens on the main thread. Avoid doing it in `Update`. Use the synchronous conversion methods in Unity's .NET Standard build. For iOS set the deployment target to 17.4 or later.
