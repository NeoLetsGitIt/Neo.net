using Microsoft.Extensions.DependencyInjection;
using Neo.Business;
using Neo.Business.Messaging;
using Neo.Business.Validation;
using Neo.Core.Results;
using Neo.Testing;

namespace Neo.Framework.Tests;

public sealed record RegisterUser(string Name, string Email, int Age) : ICommand<string>;

public sealed class RegisterUserValidator : ValidatorBase<RegisterUser>
{
    protected override void Rules(ValidationContext<RegisterUser> v, RegisterUser x)
    {
        v.Required(x.Name).MaxLength(x.Name, 5);
        v.Email(x.Email);
        v.Must(x.Age >= 14, "만 14세 이상만 가입할 수 있습니다.", nameof(x.Age));
    }
}

public sealed class RegisterUserHandler : ICommandHandler<RegisterUser, string>
{
    public static int Calls;

    public Task<Result<string>> HandleAsync(RegisterUser request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        return Task.FromResult(Result.Success("user-" + request.Name));
    }
}

public class BusinessTests
{
    private static ServiceProvider Build() => TestServices.Build(s =>
    {
        s.AddNeoBusiness(typeof(BusinessTests).Assembly);
        s.AddScoped<Neo.Data.Repositories.IUnitOfWork, Neo.Data.InMemory.InMemoryUnitOfWork>();
    });

    [Fact]
    public void Validator_collects_errors_with_property_names()
    {
        var result = new RegisterUserValidator().Validate(new RegisterUser("", "bad", 10));

        Assert.False(result.IsValid);
        Assert.Contains("Name", result.Errors.Keys);
        Assert.Contains("Email", result.Errors.Keys);
        Assert.Contains("Age", result.Errors.Keys);
    }

    [Fact]
    public async Task Dispatcher_runs_handler_when_valid()
    {
        await using var sp = Build();
        await using var scope = sp.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        var result = await dispatcher.SendAsync(new RegisterUser("neo", "neo@test.com", 20));

        Assert.True(result.IsSuccess);
        Assert.Equal("user-neo", result.Value);
    }

    [Fact]
    public async Task Dispatcher_short_circuits_on_validation_failure()
    {
        await using var sp = Build();
        await using var scope = sp.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();
        var before = RegisterUserHandler.Calls;

        var result = await dispatcher.SendAsync(new RegisterUser("toolongname", "neo@test.com", 20));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal(before, RegisterUserHandler.Calls);
    }
}
