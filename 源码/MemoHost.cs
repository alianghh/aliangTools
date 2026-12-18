using System;
using System.Threading;
using System.Windows.Threading;

namespace AliangTools
{
    // 编辑器需要 STA 消息循环；仅在启用便签时创建，代理守卫仍在原来的线程运行。
    sealed class MemoHost : IDisposable
    {
        Thread thread;
        MemoWindow window;

        public void Apply(MemoConfig options)
        {
            if (!options.Enabled) { Dispose(); return; }
            if (window != null && thread != null && thread.IsAlive)
            {
                window.Dispatcher.Invoke(new Action(delegate { window.Apply(options); }));
                return;
            }
            using (var ready = new ManualResetEvent(false))
            {
                thread = new Thread(delegate()
                {
                    try
                    {
                        Dispatcher.CurrentDispatcher.UnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
                        {
                            Log.Error(Log.Memo, "备忘录窗口出错：" + e.Exception);
                            e.Handled = true;
                        };
                        window = new MemoWindow(options);
                        window.Show();
                        Log.Write(Log.Memo, "桌面便签已显示");
                    }
                    catch (Exception ex) { window = null; Log.Error(Log.Memo, "打开备忘录失败：" + ex); }
                    finally { ready.Set(); }
                    if (window != null) Dispatcher.Run();
                });
                thread.IsBackground = true;
                thread.Name = "备忘录";
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.WaitOne();
            }
        }

        public void Dispose()
        {
            if (window != null && thread != null && thread.IsAlive)
            {
                window.Dispatcher.Invoke(new Action(window.Finish));
                Log.Write(Log.Memo, "桌面便签已关闭");
            }
            if (thread != null) thread.Join();
            window = null;
            thread = null;
        }
    }
}
