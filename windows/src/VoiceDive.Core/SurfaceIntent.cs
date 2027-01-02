using System.Text.RegularExpressions;

namespace VoiceDive.Core;

public enum SurfaceKind { Action, Answer, Annotation, Clarification }

public static class SurfaceIntent
{
    public static SurfaceKind Classify(string text)
    {
        if (IsAnnotation(text)) return SurfaceKind.Annotation;
        if (IsAmbiguous(text)) return SurfaceKind.Clarification;
        return Reflex.IsQuestion(text) ||
            Regex.IsMatch(text,@"^\s*(?:can you|could you)\s+(?:hear|see|understand|follow)\b",RegexOptions.IgnoreCase)
            ? SurfaceKind.Answer : SurfaceKind.Action;
    }
    public static bool IsAnnotation(string text)
    {
        var compact=Regex.Replace(text,@"\s+","");
        return new[]{"标注","批注","圈出","圈一下","圈起来","画圈","画个圈","画箭头","标箭头","高亮",
                     "标出来","标一下","划重点","画一下","画出来","画个","画一张","画一幅","帮我画","给我画","绘制","画张图","画个图","示意图"}.Any(compact.Contains) ||
               Regex.IsMatch(text,@"\b(?:annotat\w*|highlight|mark\s*up|underline|sketch(?:ing)?|draw|diagram|arrow|point\s+to)\b|\bcircle\s+(?:this|that|the|it)\b",RegexOptions.IgnoreCase);
    }
    public static bool IsAmbiguous(string text)
    {
        string s=Reflex.Normalize(text);
        if (s is "这个" or "那个" or "它" or "这里" or "那里" or "弄一下" or "弄一下这个" or "弄一下那个" or "处理一下" or "改一下"
            or "看看" or "这个怎么办" or "那个怎么办" or "this" or "that" or "it" or "thisone" or "thatone"
            or "doit" or "dothat" or "fixit" or "changeit" or "handleit" or "lookatthis" or "lookatthat") return true;
        return s.Length<=12 && new[]{"这个","那个","它","这里","那里","this","that","it"}.Any(s.Contains)
               && new[]{"弄","搞","处理","改","看看","做","用","fix","change","handle","do","use"}.Any(s.Contains);
    }
}
