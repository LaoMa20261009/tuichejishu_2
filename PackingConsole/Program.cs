using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace TuichePacking
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveExcelReader;
            bool ownsMutex;
            using (var mutex = new Mutex(true, @"Local\TuichePacking.WinForms", out ownsMutex))
            {
                if (!ownsMutex)
                {
                    MessageBox.Show("装箱计数系统已在运行。", "螃蟹装箱计数系统");
                    return;
                }
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new MainForm(PackingState.Open(PackingState.DefaultPath)));
                }
                catch (Exception error)
                {
                    MessageBox.Show(error.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        internal static Assembly ResolveExcelReader(object sender, ResolveEventArgs args)
        {
            if (new AssemblyName(args.Name).Name != "ExcelDataReader")
                return null;
            using (var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("TuichePacking.ExcelDataReader.dll"))
            using (var bytes = new MemoryStream())
            {
                stream.CopyTo(bytes);
                return Assembly.Load(bytes.ToArray());
            }
        }
    }
}
