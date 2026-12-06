using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.App.Mvvm;
using Neo.App.Settings;
using Neo.Core.Results;
using Neo.Network.Http;
using Neo.Network.Tcp;
using Neo.Security;

namespace Neo.Framework.Tests;

public class SecurityTests
{
    [Fact]
    public void Password_hash_and_verify()
    {
        var hasher = new Pbkdf2PasswordHasher(iterations: 10_000);
        var hash = hasher.Hash("P@ssw0rd!");

        Assert.True(hasher.Verify("P@ssw0rd!", hash));
        Assert.False(hasher.Verify("wrong", hash));
        Assert.False(hasher.NeedsRehash(hash));
        Assert.True(new Pbkdf2PasswordHasher(20_000).NeedsRehash(hash));
    }

    [Fact]
    public void Aes_gcm_roundtrip_and_tamper_detection()
    {
        var encryptor = new AesGcmEncryptor(new EncryptionOptions { Key = EncryptionOptions.GenerateKey() });
        var cipher = encryptor.Encrypt("주민번호 900101-1234567");

        Assert.Equal("주민번호 900101-1234567", encryptor.Decrypt(cipher));

        var bytes = Convert.FromBase64String(cipher);
        bytes[^1] ^= 0xFF;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => encryptor.Decrypt(Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void Secure_random_codes()
    {
        Assert.Matches("^[0-9]{6}$", SecureRandom.NumericCode());
        Assert.Equal(43, SecureRandom.Token().Length);
    }
}

public class NetworkTests
{
    [Fact]
    public async Task Tcp_server_echoes_framed_messages()
    {
        await using var server = new TcpMessageServer(new IPEndPoint(IPAddress.Loopback, 0),
            (session, message, ct) => session.SendAsync(message, ct));
        server.Start();

        await using var client = new TcpMessageClient();
        await client.ConnectAsync("127.0.0.1", server.LocalEndPoint.Port);

        await client.SendTextAsync("안녕하세요");
        await client.SendTextAsync(new string('x', 100_000));

        Assert.Equal("안녕하세요", await client.ReceiveTextAsync());
        Assert.Equal(100_000, (await client.ReceiveTextAsync())!.Length);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses;

        public StubHandler(params HttpResponseMessage[] responses) => _responses = new Queue<HttpResponseMessage>(responses);

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed record Dto(int Id, string Name);

    private sealed class DemoClient : ApiClientBase
    {
        public DemoClient(HttpClient http) : base(http, NullLogger.Instance)
        {
        }

        public Task<Result<Dto>> Get(int id) => GetAsync<Dto>($"items/{id}");
    }

    [Fact]
    public async Task Api_client_retries_transient_errors_and_maps_result()
    {
        var stub = new StubHandler(
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new Dto(1, "a")) });
        var http = new HttpClient(new RetryHandler(3, TimeSpan.FromMilliseconds(1)) { InnerHandler = stub }) { BaseAddress = new Uri("http://test/") };

        var result = await new DemoClient(http).Get(1);

        Assert.True(result.IsSuccess);
        Assert.Equal("a", result.Value.Name);
        Assert.Equal(2, stub.Calls);
    }

    [Fact]
    public async Task Api_client_maps_problem_details_to_error()
    {
        var problem = new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = JsonContent.Create(new { title = "리소스 없음", detail = "상품이 없습니다.", code = "product.not_found" }),
        };
        var http = new HttpClient(new StubHandler(problem)) { BaseAddress = new Uri("http://test/") };

        var result = await new DemoClient(http).Get(9);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal("product.not_found", result.Error.Code);
        Assert.Equal("상품이 없습니다.", result.Error.Message);
    }
}

public class AppTests
{
    private sealed class CounterViewModel : ViewModelBase
    {
        private int _count;

        public int Count
        {
            get => _count;
            set => SetProperty(ref _count, value);
        }
    }

    [Fact]
    public void ObservableObject_raises_only_on_change()
    {
        var vm = new CounterViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Count = 1;
        vm.Count = 1;

        Assert.Equal(new[] { "Count" }, raised);
    }

    [Fact]
    public async Task AsyncRelayCommand_prevents_reentry()
    {
        var gate = new TaskCompletionSource();
        var runs = 0;
        var command = new AsyncRelayCommand(async () =>
        {
            runs++;
            await gate.Task;
        });

        var first = command.ExecuteAsync();
        Assert.False(command.CanExecute(null));
        await command.ExecuteAsync(); // 실행 중이므로 무시
        gate.SetResult();
        await first;

        Assert.Equal(1, runs);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public async Task Settings_store_persists_values()
    {
        var path = Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N"), "settings.json");
        var store = new JsonFileSettingsStore(path);
        store.Set("theme", "dark");
        store.Set("fontSize", 14);
        await store.SaveAsync();

        var reloaded = new JsonFileSettingsStore(path);
        Assert.Equal("dark", reloaded.Get<string>("theme"));
        Assert.Equal(14, reloaded.Get<int>("fontSize"));
        Assert.Equal(1, reloaded.Get("missing", 1));
    }
}
