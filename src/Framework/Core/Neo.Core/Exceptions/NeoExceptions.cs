using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Core.Exceptions;

/// <summary>프레임워크 공통 예외의 기반 클래스. 웹 계층에서 ProblemDetails 로 변환된다.</summary>
public class NeoException : Exception
{
    public NeoException(string message, string code = "error", Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }

    public virtual ErrorType ErrorType => ErrorType.Failure;

    public virtual Error ToError() => new(Code, Message, ErrorType);
}

public sealed class NotFoundException : NeoException
{
    public NotFoundException(string entityName, object key)
        : base(NeoText.Get("neo.error.not_found", entityName, key), "not_found")
    {
    }

    public override ErrorType ErrorType => ErrorType.NotFound;
}

public sealed class ValidationException : NeoException
{
    public ValidationException(IReadOnlyDictionary<string, string[]> errors, string? message = null)
        : base(message ?? NeoText.Get("neo.error.validation"), "validation")
    {
        Errors = errors;
    }

    public IReadOnlyDictionary<string, string[]> Errors { get; }

    public override ErrorType ErrorType => ErrorType.Validation;

    public override Error ToError() => Error.Validation(Message, Errors);
}

/// <summary>도메인/비즈니스 규칙 위반.</summary>
public sealed class BusinessRuleException : NeoException
{
    public BusinessRuleException(string message, string code = "business_rule")
        : base(message, code)
    {
    }
}

public sealed class ConflictException : NeoException
{
    public ConflictException(string message, string code = "conflict")
        : base(message, code)
    {
    }

    public override ErrorType ErrorType => ErrorType.Conflict;
}

public sealed class ForbiddenException : NeoException
{
    public ForbiddenException(string? message = null)
        : base(message ?? NeoText.Get("neo.error.forbidden"), "forbidden")
    {
    }

    public override ErrorType ErrorType => ErrorType.Forbidden;
}
