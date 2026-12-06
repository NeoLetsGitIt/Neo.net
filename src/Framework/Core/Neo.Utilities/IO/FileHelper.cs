using System.Text;

namespace Neo.Utilities.IO;

public static class FileHelper
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>파일 경로의 디렉터리가 없으면 만든다.</summary>
    public static void EnsureDirectoryForFile(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    /// <summary>임시 파일에 쓴 뒤 교체하여, 쓰기 도중 실패해도 기존 파일이 깨지지 않게 한다.</summary>
    public static async Task WriteAllTextAtomicAsync(string path, string content, CancellationToken cancellationToken = default)
    {
        EnsureDirectoryForFile(path);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static async Task WriteAllBytesAtomicAsync(string path, byte[] content, CancellationToken cancellationToken = default)
    {
        EnsureDirectoryForFile(path);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, content, cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>파일명에 쓸 수 없는 문자를 '_' 로 바꾼다.</summary>
    public static string ToSafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim();
    }

    /// <summary>사람이 읽기 쉬운 크기 표현 (예: 1.5 MB).</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{size:0.#} {units[unit]}";
    }
}
