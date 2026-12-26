using System.Security.Cryptography;
using System.Text.Json;
using CounselLink.Erp.Auth;
using Microsoft.Data.SqlClient;

namespace CounselLink.Erp.Portal;

internal sealed class PortalRecovery(PortalStore store,IServiceScopeFactory scopes) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try
            {
                foreach (var key in store.Keys())
                {
                    var mutex=store.LockKey(key);
                    if (!await mutex.WaitAsync(0,stopping)) continue;
                    try
                    {
                        var ticket=store.ReadKey(key);
                        var now=DateTime.UtcNow;
                        if (ticket is null || !ticket.Blocked && !ticket.InFlight && ticket.DeadlineUtc>now &&
                            (ticket.Counseling is not null || ticket.FlowExpiresUtc>now)) continue;
                        if (ticket.IssuerSession!=Guid.Empty)
                        {
                            await using var scope=scopes.CreateAsyncScope();
                            var data=scope.ServiceProvider.GetRequiredService<AuthorityData>();
                            await using var tx=await data.Begin();
                            await data.Revoke(ticket.IssuerSession);
                            await data.Audit("portal_recovery_closed",Guid.NewGuid(),ticket.Account,ticket.IssuerSession);
                            await tx.CommitAsync(stopping);
                        }
                        store.DeleteKey(key);
                    }
                    catch (Exception error) when (error is SqlException or IOException or InvalidOperationException or CryptographicException or JsonException)
                    {
                        Console.Error.WriteLine("Portal pending revocation remains unavailable.");
                    }
                    finally { mutex.Release(); }
                }
            }
            catch (IOException) { Console.Error.WriteLine("Portal recovery store remains unavailable."); }
        } while (await timer.WaitForNextTickAsync(stopping));
    }
}
