using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Neo.Identity.Contracts;

namespace Neo.Identity.Tests;

/// <summary>로그인이 몰려도 해시 계산은 정한 수만큼만 함께 돈다 (나머지는 스레드 · DB 연결 없이 기다린다).</summary>
public class PasswordHashGateTests
{
    [Fact]
    public async Task Concurrent_guest_and_password_logins_hash_only_a_few_at_a_time()
    {
        var hasher = new CountingHasher();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Neo:Database:DatabaseName", "neo-hashgate-" + Guid.NewGuid().ToString("N"));
            builder.UseSetting("Neo:Identity:Guest:Enabled", "true");
            builder.UseSetting("Neo:Identity:MaxConcurrentPasswordHashes", "2");
            builder.ConfigureTestServices(services => services.AddSingleton<IPasswordHasher<NeoUser>>(hasher));
        });
        using var client = factory.CreateClient();
        var devices = Enumerable.Range(0, 8).Select(_ => new GuestLoginRequest { DeviceId = Guid.NewGuid().ToString("N"), DeviceSecret = new string('s', 40) }).ToList();

        // 가입(해시) 다음 다시 로그인(확인)
        for (var round = 0; round < 2; round++)
        {
            var responses = await Task.WhenAll(devices.Select(d => client.PostAsJsonAsync("/" + AccountRoutes.Guest, d)));
            Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode, r.StatusCode.ToString()));
        }

        Assert.Equal(16, hasher.Total);
        Assert.InRange(hasher.MaxTogether, 1, 2);
    }

    [Fact]
    public async Task A_cancelled_request_leaves_the_queue_without_hashing()
    {
        using var gate = new PasswordHashGate(1);
        var release = new TaskCompletionSource<int>();
        var first = gate.RunAsync(() => release.Task);
        using var cancel = new CancellationTokenSource();
        var hashed = false;
        var waiting = gate.RunAsync(() => hashed = true, cancel.Token);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        release.SetResult(1);
        await first;

        Assert.False(hashed);
        Assert.Equal(7, await gate.RunAsync(() => 7)); // 자리가 새지 않았다
    }

    private sealed class CountingHasher : IPasswordHasher<NeoUser>
    {
        private int _now;
        private int _max;
        private int _total;

        public int MaxTogether => _max;

        public int Total => _total;

        public string HashPassword(NeoUser user, string password) => Work("h:" + password);

        public PasswordVerificationResult VerifyHashedPassword(NeoUser user, string hashedPassword, string providedPassword)
            => Work(hashedPassword) == "h:" + providedPassword ? PasswordVerificationResult.Success : PasswordVerificationResult.Failed;

        private string Work(string result)
        {
            var now = Interlocked.Increment(ref _now);
            Interlocked.Increment(ref _total);
            for (int seen; now > (seen = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, seen) != seen;)
            {
            }

            Thread.Sleep(30);
            Interlocked.Decrement(ref _now);
            return result;
        }
    }
}
