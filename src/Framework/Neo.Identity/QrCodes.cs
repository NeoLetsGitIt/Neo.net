using QRCoder;

namespace Neo.Identity;

/// <summary>QR 코드 이미지 (인증 앱 등록용 otpauth:// 주소 등). 외부 서비스로 비밀키를 보내지 않도록 서버에서 직접 그린다.</summary>
public static class QrCodes
{
    /// <summary>&lt;img src="..."&gt; 에 바로 쓸 수 있는 PNG data URI.</summary>
    public static string ToPngDataUri(string text, int pixelsPerModule = 6)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(pixelsPerModule);
        return "data:image/png;base64," + Convert.ToBase64String(png);
    }
}
