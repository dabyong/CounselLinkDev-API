using CounselLink.Erp.Auth;
using Microsoft.AspNetCore.Identity;

namespace Pilot;

// Scoped to the current transaction and purpose. Only the pending credential can pass its test.
sealed class Store : IUserStore<PasskeyAccount>, IUserPasskeyStore<PasskeyAccount>
{
    public Guid Actor;
    public IList<UserPasskeyInfo> Allowed=[];
    public Task<string> GetUserIdAsync(PasskeyAccount user,CancellationToken ct)=>Task.FromResult(user.Id.ToString("D"));
    public Task<PasskeyAccount?> FindByIdAsync(string id,CancellationToken ct)=>
        Task.FromResult<PasskeyAccount?>(id==Actor.ToString("D")?new(Actor):null);
    public Task<PasskeyAccount?> FindByPasskeyIdAsync(byte[] id,CancellationToken ct)=>
        Task.FromResult<PasskeyAccount?>(Allowed.Any(k=>k.CredentialId.SequenceEqual(id))?new(Actor):null);
    public Task<UserPasskeyInfo?> FindPasskeyAsync(PasskeyAccount user,byte[] id,CancellationToken ct)=>
        Task.FromResult(user.Id==Actor?Allowed.SingleOrDefault(k=>k.CredentialId.SequenceEqual(id)):null);
    public Task<IList<UserPasskeyInfo>> GetPasskeysAsync(PasskeyAccount user,CancellationToken ct)=>
        Task.FromResult<IList<UserPasskeyInfo>>(user.Id==Actor?Allowed:[]);
    public void Dispose() { }
    public Task AddOrUpdatePasskeyAsync(PasskeyAccount user, UserPasskeyInfo passkey, CancellationToken ct) => throw new NotSupportedException();
    public Task RemovePasskeyAsync(PasskeyAccount user, byte[] id, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityResult> CreateAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityResult> UpdateAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityResult> DeleteAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task<PasskeyAccount?> FindByNameAsync(string name, CancellationToken ct) => throw new NotSupportedException();
    public Task<string?> GetUserNameAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task SetUserNameAsync(PasskeyAccount user, string? name, CancellationToken ct) => throw new NotSupportedException();
    public Task<string?> GetNormalizedUserNameAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task SetNormalizedUserNameAsync(PasskeyAccount user, string? name, CancellationToken ct) => throw new NotSupportedException();
}
