using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IccCeDictation;
using IccCeDictation.Services;

namespace HostUiSmoke
{
    /// <summary>
    /// 验证与宿主控件的集成：真实构造 ToolbarImageButton 与 PopupShellContent，
    /// 确认 API 用法、图标几何、弹窗外壳在运行时不抛异常，并渲染成 PNG 供肉眼检查。
    /// 运行：dotnet run --project tests/HostUiSmoke
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            var outDir = args.Length > 0 ? args[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shots");
            Directory.CreateDirectory(outDir);

            var root = Path.Combine(Path.GetTempPath(), "icc-dictation-host-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            WordBookStore.Initialize(root);
            WordBookStore.EnsureSampleBooks();

            var plugin = new DictationPlugin();

            // 入口类的两个工厂方法都是私有实例方法，这里用反射直接调用
            var button = Call(plugin, "CreateToolbarButton") as FrameworkElement;
            var popup = Call(plugin, "CreatePopupContent") as FrameworkElement;

            if (button == null || popup == null)
            {
                Console.WriteLine("[FAIL] 工厂方法返回 null");
                return 1;
            }

            Console.WriteLine("ToolbarImageButton 构造成功：" + button.GetType().FullName);
            Console.WriteLine("PopupShellContent 构造成功：" + popup.GetType().FullName);

            var image = button as Ink_Canvas.Controls.ToolbarImageButton;
            if (image != null)
            {
                Console.WriteLine("  按钮尺寸：" + image.Width + " x " + image.Height);
                Console.WriteLine("  Label：" + image.Label);
                Console.WriteLine("  图标几何：" + (image.IconGeometryDrawing?.Geometry != null ? "已设置" : "缺失"));
            }

            // 宿主里工具栏背景偏浅灰，这里用同色背景看真实对比度
            Render(button, 120, 120, Path.Combine(outDir, "toolbar-button.png"), "#F3F3F3");
            // 面板加了「源 / 词库」两行后更高了，画布给足高度看完整内容
            Render(popup, 520, 640, Path.Combine(outDir, "popup-shell.png"), "#EDEDED");

            Console.WriteLine("图片输出目录：" + outDir);

            try { Directory.Delete(root, true); } catch (Exception) { }
            return 0;
        }

        private static object Call(object target, string method)
        {
            var info = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (info == null)
            {
                Console.WriteLine("[FAIL] 找不到方法 " + method);
                return null;
            }

            try
            {
                return info.Invoke(target, null);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] " + method + " 抛异常：" + (ex.InnerException ?? ex));
                return null;
            }
        }

        private static void Render(FrameworkElement element, int width, int height, string path, string backgroundHex)
        {
            var host = new Border
            {
                Background = (Brush)new BrushConverter().ConvertFromString(backgroundHex),
                Child = element,
                Width = width,
                Height = height
            };

            host.Measure(new Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path))
                encoder.Save(stream);

            Console.WriteLine("  已输出 " + Path.GetFileName(path));
        }
    }
}
