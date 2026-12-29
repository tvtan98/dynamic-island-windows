using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Windows.Foundation;

namespace DynamicIsland
{
    /// <summary>
    /// Makes WinRT operations awaitable. The stock extension lives in System.Runtime.WindowsRuntime.dll, which
    /// the csc.exe bundled with Windows cannot match against the split Windows.*.winmd files.
    /// </summary>
    static class WinRtAwait
    {
        public static TaskAwaiter<T> GetAwaiter<T>(this IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>();
            op.Completed = (o, status) =>
            {
                if (status == AsyncStatus.Completed)
                {
                    try { tcs.TrySetResult(o.GetResults()); } catch (Exception ex) { tcs.TrySetException(ex); }
                }
                else if (status == AsyncStatus.Canceled) tcs.TrySetCanceled();
                else tcs.TrySetException(o.ErrorCode ?? new Exception("WinRT operation failed"));
            };
            return tcs.Task.GetAwaiter();
        }
    }
}
