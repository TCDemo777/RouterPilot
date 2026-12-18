using System.Threading;
using System.Threading.Tasks;
using RouterPilot.Models;

namespace RouterPilot.Services;

public interface IRouterManagerProvider : IAsyncDisposable
{
    Task<RouterManager> GetRouterManagerAsync(
        CancellationToken cancellationToken = default);

    RouterManager CreateTransientAdGuardTestManager(
        RouterProfile profile,
        string routerPassword,
        string dedicatedAdGuardPassword);

    void Invalidate();
    Task ResetAsync(CancellationToken cancellationToken = default);
}
