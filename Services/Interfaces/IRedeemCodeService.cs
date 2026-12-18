using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models;

namespace TrustSP.Services.Interfaces
{
    public interface IRedeemCodeService
    {
        Task<RedeemCodeFeed?> GetLatestFeedAsync(CancellationToken token = default);
    }
}