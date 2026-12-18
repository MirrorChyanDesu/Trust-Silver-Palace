using System.Threading;
using OpenCvSharp;
using SharpDX.Direct3D11;

namespace TrustSP.Services.Game.Capture
{
    /// <summary>
    /// Staging 纹理 → Mat 回读。
    /// region 非 null 时按区域裁剪（去掉标题栏/边框），否则整纹理拷贝。
    /// </summary>
    public static class Texture2DExtensions
    {
        private const int DxgiErrorWasStillDrawing = unchecked((int)0x887A000A);

        /// <summary>
        /// 拷贝 + 回读 + BGRA2BGR。blocked = 是否走入了阻塞等待（GPU 繁忙、非阻塞取图多次没拿到）。
        /// 失败时抛异常，由调用方记录原因。
        /// </summary>
        public static Mat CreateMat(this Texture2D staging, Device d3dDevice, Texture2D surfaceTexture,
            ResourceRegion? region, out bool blocked)
        {
            blocked = false;
            var ctx = d3dDevice.ImmediateContext;
            if (region != null)
                ctx.CopySubresourceRegion(surfaceTexture, 0, region, staging, 0);
            else
                ctx.CopyResource(surfaceTexture, staging);

            // 先非阻塞取：GPU 还没拷完就直接丢这一帧，不把回调线程卡在 Map 上
            if (!TryMapNonBlocking(ctx, staging, out var dataBox))
            {
                blocked = true;
                bool mapped = false;
                for (int i = 0; i < 20 && !mapped; i++)
                {
                    Thread.Sleep(1);
                    mapped = TryMapNonBlocking(ctx, staging, out dataBox);
                }
                // 重试仍拿不到才阻塞等一次，保证 GPU 持续繁忙时也有帧可取（此时不占用任何消费者线程）
                if (!mapped)
                    dataBox = ctx.MapSubresource(staging, 0, MapMode.Read, MapFlags.None);
            }

            try
            {
                using var mat = Mat.FromPixelData(staging.Description.Height, staging.Description.Width,
                    MatType.CV_8UC4, dataBox.DataPointer, (long)dataBox.RowPitch);
                var dst = new Mat();
                Cv2.CvtColor(mat, dst, ColorConversionCodes.BGRA2BGR);
                return dst;
            }
            finally
            {
                ctx.UnmapSubresource(staging, 0);
            }
        }

        private static bool TryMapNonBlocking(DeviceContext ctx, Texture2D staging, out SharpDX.DataBox dataBox)
        {
            try
            {
                dataBox = ctx.MapSubresource(staging, 0, MapMode.Read, MapFlags.DoNotWait);
                if (dataBox.DataPointer != IntPtr.Zero)
                    return true;
                // GPU 没拷完时 Map 不会抛异常，而是返回空 DataBox，成对 Unmap 后当作未就绪
                ctx.UnmapSubresource(staging, 0);
                dataBox = default;
                return false;
            }
            catch (SharpDX.SharpDXException ex) when (ex.ResultCode.Code == DxgiErrorWasStillDrawing)
            {
                dataBox = default;
                return false;
            }
        }
    }
}