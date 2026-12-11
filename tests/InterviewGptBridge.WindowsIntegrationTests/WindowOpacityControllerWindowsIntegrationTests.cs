using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using InterviewGptBridge.Services;
using Xunit;
using Forms = System.Windows.Forms;

namespace InterviewGptBridge.WindowsIntegrationTests;

/// <summary>
/// Guards how WS_EX_LAYERED is applied to the window that hosts WebView2.
/// </summary>
/// <remarks>
/// A fully opaque window must not be layered at all. Layering puts the window on a
/// redirection surface, and WebView2 paints through DirectComposition rather than that
/// surface, so the page shows for a moment and then turns into a black rectangle. Once the
/// window really is translucent the descendants have to be layered too, otherwise the
/// browser keeps painting at full strength inside a faded frame.
/// </remarks>
public sealed class WindowOpacityControllerWindowsIntegrationTests
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;

    [Fact]
    public void FullOpacity_LeavesNoWindowLayered()
    {
        RunStaTest(static () =>
        {
            using var form = CreateFormWithNestedChildren(out var child, out var grandChild);

            WindowOpacityController.ApplyWindowTree(form.Handle, 1.0);

            Assert.False(IsLayered(form.Handle), "An opaque host window must not be layered, or WebView2 renders black.");
            Assert.False(IsLayered(child.Handle), "A child window must not be layered at full opacity.");
            Assert.False(IsLayered(grandChild.Handle), "A nested child window must not be layered at full opacity.");

            form.Close();
        });
    }

    [Fact]
    public void FullOpacity_RemovesLayeringThatIsAlreadyInPlace()
    {
        RunStaTest(static () =>
        {
            using var form = CreateFormWithNestedChildren(out var child, out var grandChild);

            WindowOpacityController.ApplyWindowTree(form.Handle, 0.6);
            Assert.True(IsLayered(form.Handle));
            Assert.True(IsLayered(child.Handle));

            WindowOpacityController.ApplyWindowTree(form.Handle, 1.0);

            Assert.False(IsLayered(form.Handle), "Returning to full opacity must clear the layered style.");
            Assert.False(IsLayered(child.Handle));
            Assert.False(IsLayered(grandChild.Handle));

            form.Close();
        });
    }

    [Fact]
    public void PartialOpacity_LayersTheWholeWindowTree()
    {
        RunStaTest(static () =>
        {
            using var form = CreateFormWithNestedChildren(out var child, out var grandChild);

            WindowOpacityController.ApplyWindowTree(form.Handle, 0.6);

            Assert.True(IsLayered(form.Handle), "The top-level window should carry the opacity.");
            Assert.True(IsLayered(child.Handle), "Children fade with the host so the content dims too.");
            Assert.True(IsLayered(grandChild.Handle), "Nested children fade with the host as well.");

            form.Close();
        });
    }

    [Theory]
    [InlineData("Chrome_WidgetWin_1")]
    [InlineData("Chrome_RenderWidgetHostHWND")]
    [InlineData("Intermediate D3D Window")]
    public void BrowserCompositorClass_IsLeftAlone(string className)
    {
        Assert.True(WindowOpacityController.IsBrowserCompositorClass(className));
    }

    [Theory]
    [InlineData("WindowsForms10.Window")]
    [InlineData("Static")]
    [InlineData("")]
    public void AppOwnedClass_IsNotTreatedAsBrowserCompositor(string className)
    {
        Assert.False(WindowOpacityController.IsBrowserCompositorClass(className));
    }

    private static Forms.Form CreateFormWithNestedChildren(out Forms.Panel child, out Forms.Panel grandChild)
    {
        var form = new Forms.Form
        {
            Width = 240,
            Height = 160,
            Left = -32000,
            Top = -32000,
            StartPosition = Forms.FormStartPosition.Manual,
            Text = "WindowOpacityController Integration Test"
        };

        grandChild = new Forms.Panel { Width = 60, Height = 40 };
        child = new Forms.Panel { Width = 120, Height = 80 };
        child.Controls.Add(grandChild);
        form.Controls.Add(child);
        form.Show();

        return form;
    }

    private static bool IsLayered(IntPtr hwnd)
    {
        return (GetWindowLong(hwnd, GwlExStyle) & WsExLayered) != 0;
    }

    private static void RunStaTest(Action test)
    {
        if (!Environment.UserInteractive || !OperatingSystem.IsWindows())
        {
            return;
        }

        Exception? exception = null;
        using var completed = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
            finally
            {
                completed.Set();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(completed.Wait(TimeSpan.FromSeconds(10)), "The window opacity integration test did not complete.");

        if (exception is not null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
}
