using Neo.CodeGen.Loading;
using Neo.CodeGen.Locking;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen;

/// <summary>모델 폴더 하나를 읽고 검사한 결과.</summary>
/// <param name="Signatures">손으로 쓴 SP 연결(Proc ref, 대소문자 무시) → .sql 에서 읽은 시그니처. 대조에 성공한 것만 들어 있다.</param>
public sealed record PipelineResult(
    string ModelDirectory,
    CodeGenConfig? Config,
    EntityModel Model,
    ModelLock? Lock,
    IReadOnlyList<LockChange> Changes,
    IReadOnlyDictionary<string, ProcSignature> Signatures,
    DiagnosticBag Diagnostics);

public static class Pipeline
{
    /// <summary>설정 → 모델 읽기(XSD) → 의미 검사 → 손으로 쓴 SP 시그니처 대조 → 잠금 파일 비교.</summary>
    public static PipelineResult Analyze(string modelDirectory, bool allowDrop)
    {
        var d = new DiagnosticBag();
        var config = CodeGenConfig.Load(modelDirectory, d);
        var model = ModelLoader.Load(modelDirectory, d);
        var none = new Dictionary<string, ProcSignature>();

        // 구조 오류가 있으면 일부 파일이 빠진 모델이라 의미 검사 · 잠금 비교가 엉뚱한 결과를 낸다
        if (d.HasErrors)
            return new PipelineResult(modelDirectory, config, model, null, [], none, d);

        ModelValidator.Validate(model, d);
        if (config?.IsEf == true) EfModelValidator.Validate(model, d);
        else ModelValidator.ValidateProcedureMode(model, d);
        var signatures = d.HasErrors ? none : ProcSignatureBinder.Bind(model, config?.SqlServerSource(modelDirectory), d);
        var lockFile = ModelLock.Load(modelDirectory, d);
        var changes = d.HasErrors ? [] : LockDiff.Compare(model, lockFile, allowDrop, d);
        return new PipelineResult(modelDirectory, config, model, lockFile, changes, signatures, d);
    }
}
