using System.Collections.Generic;
using Bunnagetaro5.Services;
using Bunnagetaro5.Session;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>J209: 完了の一言（状態欄）。2段の処理で1段目に失敗して画像を直接送った時は、それも画面に出す</summary>
public class DoneNoteTests
{
    [Fact]
    public void J209_ふつうの完了は今まで通り_1段目に失敗して直接送った時はそれも言う()
    {
        Assert.Equal(Lang.T("完了（手動）", "Done (manual)"), ThrowController.DoneNote("manual", new Dictionary<string, object?>()));
        Assert.Equal(Lang.T("完了（自動・上限で打ち切り）", "Done (auto, stopped at the limit)"),
            ThrowController.DoneNote("auto", new Dictionary<string, object?> { ["truncated"] = "num_predict" }));
        string fb = ThrowController.DoneNote("manual", new Dictionary<string, object?> { ["pipeline"] = "ocr_fallback_direct" });
        Assert.Contains(Lang.T("文字起こし（1段目）に失敗したので、画像を直接送りました", "transcription (step 1) failed, so the image was sent directly"), fb);
        // ほかの道（2段の処理がうまくいった時など）では言わない
        Assert.DoesNotContain(Lang.T("直接送りました", "sent directly"),
            ThrowController.DoneNote("manual", new Dictionary<string, object?> { ["pipeline"] = "ocr_split" }));
    }
}
