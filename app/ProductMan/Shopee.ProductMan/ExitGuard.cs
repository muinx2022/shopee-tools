namespace Shopee.Upload;

/// <summary>Câu trả của hộp "Có thay đổi chưa lưu. Lưu trước khi thoát?".</summary>
public enum ExitAnswer { Yes, No, Cancel }

/// <summary>
/// Luật hỏi lúc đóng app (chuyển nguyên từ <c>MainWindow.OnClosing</c> cũ của exe Product Man): không có thay đổi chưa lưu → cho đóng; có → hỏi Có/Không/Huỷ.
/// Huỷ → chặn đóng. Có mà lưu không được (còn lỗi) → báo rồi chặn đóng. Không → bỏ thay đổi, cho đóng. Thuần logic, hộp thoại tiêm vào để test.
/// </summary>
public static class ExitGuard
{
    /// <param name="isDirty">VM có thay đổi chưa lưu.</param>
    /// <param name="ask">Hỏi người dùng (chỉ gọi khi <paramref name="isDirty"/>).</param>
    /// <param name="trySave">Lưu; false = còn lỗi.</param>
    /// <param name="saveFailed">Báo "chưa lưu được" (chỉ gọi khi Có mà lưu hỏng).</param>
    /// <returns>true = được phép đóng app.</returns>
    public static bool MayClose(bool isDirty, Func<ExitAnswer> ask, Func<bool> trySave, Action saveFailed)
    {
        if (!isDirty) return true;
        var answer = ask();
        if (answer == ExitAnswer.Cancel) return false;
        if (answer == ExitAnswer.Yes && !trySave())
        {
            saveFailed();
            return false;
        }
        return true;
    }
}
