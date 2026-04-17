using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Klipper.App.Services;
using System.Runtime.InteropServices;

namespace Klipper.App.Controls;

public sealed class MpvVideoHost : NativeControlHost
{
    public static readonly StyledProperty<IVideoPreviewController?> ControllerProperty =
        AvaloniaProperty.Register<MpvVideoHost, IVideoPreviewController?>(nameof(Controller));

    private IntPtr nativeHandle;
    private string? nativeHandleDescriptor;
    private IntPtr linuxDisplay;

    static MpvVideoHost()
    {
        ControllerProperty.Changed.AddClassHandler<MpvVideoHost>((host, change) =>
            host.OnControllerChanged(
                change.OldValue is IVideoPreviewController oldController ? oldController : null,
                change.NewValue is IVideoPreviewController newController ? newController : null));
    }

    public IVideoPreviewController? Controller
    {
        get => GetValue(ControllerProperty);
        set => SetValue(ControllerProperty, value);
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (OperatingSystem.IsWindows())
        {
            nativeHandle = CreateWin32Host(parent.Handle);
            nativeHandleDescriptor = "HWND";
            Controller?.AttachToHost(nativeHandle, nativeHandleDescriptor);
            return new PlatformHandle(nativeHandle, nativeHandleDescriptor);
        }

        if (OperatingSystem.IsLinux()
            && (string.Equals(parent.HandleDescriptor, "X11", StringComparison.OrdinalIgnoreCase)
                || string.Equals(parent.HandleDescriptor, "XID", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                linuxDisplay = XOpenDisplay(null);
                if (linuxDisplay == IntPtr.Zero)
                {
                    Controller?.ReportHostError("Az X11 preview host nem érhető el ezen a rendszeren.");
                    return base.CreateNativeControlCore(parent);
                }

                nativeHandle = XCreateSimpleWindow(
                    linuxDisplay,
                    parent.Handle,
                    0,
                    0,
                    1,
                    1,
                    0,
                    0,
                    0);

                XMapWindow(linuxDisplay, nativeHandle);
                XFlush(linuxDisplay);

                nativeHandleDescriptor = "XID";
                Controller?.AttachToHost(nativeHandle, nativeHandleDescriptor);
                return new PlatformHandle(nativeHandle, nativeHandleDescriptor);
            }
            catch (DllNotFoundException)
            {
                Controller?.ReportHostError("Hiányzik az X11 runtime a previewhoz. Telepítsd az X11 csomagokat, vagy indítsd X11/XWayland alatt.");
                return base.CreateNativeControlCore(parent);
            }
            catch (Exception exception)
            {
                Controller?.ReportHostError($"A Linuxos preview host nem indult el: {exception.Message}");
                return base.CreateNativeControlCore(parent);
            }
        }

        return base.CreateNativeControlCore(parent);
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        Controller?.DetachFromHost();

        if (OperatingSystem.IsWindows() && control.Handle != IntPtr.Zero)
        {
            DestroyWindow(control.Handle);
        }
        else if (OperatingSystem.IsLinux() && linuxDisplay != IntPtr.Zero && control.Handle != IntPtr.Zero)
        {
            XDestroyWindow(linuxDisplay, control.Handle);
            XCloseDisplay(linuxDisplay);
            linuxDisplay = IntPtr.Zero;
        }
        else
        {
            base.DestroyNativeControlCore(control);
        }

        nativeHandle = IntPtr.Zero;
        nativeHandleDescriptor = null;
    }

    private void OnControllerChanged(IVideoPreviewController? oldController, IVideoPreviewController? newController)
    {
        oldController?.DetachFromHost();

        if (newController is not null && nativeHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(nativeHandleDescriptor))
        {
            newController.AttachToHost(nativeHandle, nativeHandleDescriptor);
        }
    }

    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        int exStyle,
        string className,
        string? windowName,
        int style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parentHandle,
        IntPtr menuHandle,
        IntPtr instanceHandle,
        IntPtr param);

    [DllImport("user32", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr windowHandle);

    private static IntPtr CreateWin32Host(IntPtr parentHandle)
    {
        const int WsChild = 0x40000000;
        const int WsVisible = 0x10000000;
        const int WsClipSiblings = 0x04000000;
        const int WsClipChildren = 0x02000000;

        var handle = CreateWindowExW(
            0,
            "static",
            null,
            WsChild | WsVisible | WsClipSiblings | WsClipChildren,
            0,
            0,
            1,
            1,
            parentHandle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);

        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("Nem sikerült létrehozni a Windows preview hostot.");
        }

        return handle;
    }

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(string? displayName);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XCreateSimpleWindow(
        IntPtr display,
        IntPtr parent,
        int x,
        int y,
        uint width,
        uint height,
        uint borderWidth,
        ulong border,
        ulong background);

    [DllImport("libX11.so.6")]
    private static extern int XMapWindow(IntPtr display, IntPtr window);

    [DllImport("libX11.so.6")]
    private static extern int XDestroyWindow(IntPtr display, IntPtr window);

    [DllImport("libX11.so.6")]
    private static extern int XFlush(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);
}
