using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using RimWorld.Planet;
using RimWorldWaylith.Rendering;
using UnityEngine;
using UnityStubs.Rendering;
using Verse;
using FrameTiming = Waylith.Rendering.FrameTiming;
using GraphicsDevice = Waylith.Graphics.GraphicsDevice;

namespace Subcore.Link.Handlers;

/// <summary>
/// Draws the map or world into a texture when the game has no visible window.
/// </summary>
/// <remarks>
/// Three things are missing while the window is hidden, and Camera.Render() makes up for none of them:
/// the game only sets UI.screenWidth and UI.screenHeight while it draws its interface, so it works out an
/// empty view and queues no map to draw; the map meshes are only added while a frame is put together; and
/// no frame is ever put together. So this sets the screen size for a few frames, and then runs the engine's
/// own camera capture in LateUpdate, after the game has queued everything it wants to draw.
/// </remarks>
internal sealed class OffscreenRenderer : MonoBehaviour
{
    private static readonly FieldInfo? GraphicsDeviceField =
        typeof(CameraTextureBaker).GetField("_graphicsDevice", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>The game needs a whole frame with the right screen size before the map is queued.</summary>
    private const int SettleFrames = 3;

    private int _width;
    private int _height;
    private int _frames;
    private (int Width, int Height) _previousScreen;
    private bool _restoreScreenPending;

    public bool IsDone { get; private set; }

    /// <summary>The finished picture, or null when <see cref="Failure"/> says why there is none.</summary>
    public byte[]? Png { get; private set; }

    public string? Failure { get; private set; }

    public static OffscreenRenderer Start(int width, int height)
    {
        var renderer = new GameObject("SubcoreOffscreenRenderer").AddComponent<OffscreenRenderer>();
        renderer._width = width;
        renderer._height = height;
        if (UI.screenWidth <= 0 || UI.screenHeight <= 0)
        {
            renderer._previousScreen = (UI.screenWidth, UI.screenHeight);
            renderer._restoreScreenPending = true;
            UI.screenWidth = Mathf.RoundToInt(width / Prefs.UIScale);
            UI.screenHeight = Mathf.RoundToInt(height / Prefs.UIScale);
        }

        return renderer;
    }

    [SuppressMessage("CodeQuality", "IDE0051", Justification = "Unity message")]
    private void LateUpdate()
    {
        if (IsDone || ++_frames < SettleFrames)
            return;

        try
        {
            Png = Draw(_width, _height);
        }
        catch (Exception ex)
        {
            Failure = ex is LinkCommandException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            RestoreScreenSize();
            IsDone = true;
            Destroy(gameObject);
        }
    }

    [SuppressMessage("CodeQuality", "IDE0051", Justification = "Unity message")]
    private void OnDestroy()
    {
        RestoreScreenSize();
    }

    private void RestoreScreenSize()
    {
        if (!_restoreScreenPending)
            return;

        _restoreScreenPending = false;
        (UI.screenWidth, UI.screenHeight) = _previousScreen;
    }

    private static byte[] Draw(int width, int height)
    {
        var camera = (WorldRendererUtility.DrawingMap ? Find.Camera : Find.WorldCamera)
            ?? throw Unavailable("the game has no active camera");
        if (CameraTextureRenderer.Current is not CameraTextureBaker baker
            || GraphicsDeviceField?.GetValue(baker) is not GraphicsDevice device)
        {
            throw Unavailable("this game build has no offscreen renderer that Subcore knows");
        }

        var previousTarget = camera.targetTexture;
        var previousActive = RenderTexture.active;
        RenderTexture? target = null;
        Texture2D? picture = null;

        try
        {
            target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            using (var feature = new CameraCaptureFeature(device, baker))
                feature.CaptureFrame(new FrameTiming(Time.frameCount, Time.deltaTime, Time.realtimeSinceStartup));

            RenderTexture.active = target;
            picture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false);
            picture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            picture.Apply();

            var pixels = picture.GetPixels32();
            for (var i = 0; i < pixels.Length; i++)
                pixels[i].a = byte.MaxValue;
            if (CaptureContracts.IsSingleColor(pixels.Select(static p => (p.r << 16) | (p.g << 8) | p.b)))
                throw Unavailable("the picture came out blank");
            picture.SetPixels32(pixels);
            picture.Apply();

            var png = ImageConversion.EncodeToPNG(picture);
            return png is { Length: > 0 } ? png : throw Unavailable("the picture could not be saved as PNG");
        }
        finally
        {
            camera.targetTexture = previousTarget;
            RenderTexture.active = previousActive;
            if (target is not null)
                RenderTexture.ReleaseTemporary(target);
            if (picture is not null)
                Destroy(picture);
        }
    }

    private static LinkCommandException Unavailable(string reason) => new(LinkErrorCodes.NotAvailable, reason);
}
