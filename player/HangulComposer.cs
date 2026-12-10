using System.Text;

namespace ParallaxPlayer;

// Compose the current run of two-set keyboard strokes. Looking ahead lets a
// final consonant move to the next syllable when the user adds a vowel.
internal static class HangulComposer
{
    static readonly string[] koreanRows = ["1234567890","ㅂㅈㄷㄱㅅㅛㅕㅑㅐㅔ","ㅁㄴㅇㄹㅎㅗㅓㅏㅣ","ㅋㅌㅊㅍㅠㅜㅡ"];
    static readonly string[] shiftedRows = ["1234567890","ㅃㅉㄸㄲㅆㅛㅕㅑㅒㅖ",koreanRows[2],koreanRows[3]];
    static readonly string[] latinRows = ["1234567890","QWERTYUIOP","ASDFGHJKL","ZXCVBNM"];

    internal static string[] KeyRows(bool korean,bool shifted) => korean ? (shifted ? shiftedRows : koreanRows) : latinRows;

    const string Initial = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ";
    const string Medial = "ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ";
    const string Final = " ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ";
    static readonly Dictionary<(char,char),char> pairs = new()
    {
        [('ㅗ','ㅏ')]='ㅘ', [('ㅗ','ㅐ')]='ㅙ', [('ㅗ','ㅣ')]='ㅚ',
        [('ㅜ','ㅓ')]='ㅝ', [('ㅜ','ㅔ')]='ㅞ', [('ㅜ','ㅣ')]='ㅟ', [('ㅡ','ㅣ')]='ㅢ',
        [('ㄱ','ㅅ')]='ㄳ', [('ㄴ','ㅈ')]='ㄵ', [('ㄴ','ㅎ')]='ㄶ', [('ㄹ','ㄱ')]='ㄺ',
        [('ㄹ','ㅁ')]='ㄻ', [('ㄹ','ㅂ')]='ㄼ', [('ㄹ','ㅅ')]='ㄽ', [('ㄹ','ㅌ')]='ㄾ',
        [('ㄹ','ㅍ')]='ㄿ', [('ㄹ','ㅎ')]='ㅀ', [('ㅂ','ㅅ')]='ㅄ'
    };

    internal static string Compose(string keys)
    {
        var result = new StringBuilder();
        char At(int i) => i < keys.Length ? keys[i] : '\0';
        int i=0;
        while (i < keys.Length)
        {
            int onset=Initial.IndexOf(At(i));
            if (onset>=0 && Medial.Contains(At(i+1))) i++;
            else onset=-1;
            char vowel=keys[i++];
            if (!Medial.Contains(vowel)) { result.Append(vowel); continue; }
            if (pairs.TryGetValue((vowel,At(i)),out var combined)) { vowel=combined; i++; }
            if (onset<0) { result.Append(vowel); continue; }

            int ending=0;
            if (Final.IndexOf(At(i))>0 && !Medial.Contains(At(i+1)))
            {
                char tail=keys[i++];
                if (!Medial.Contains(At(i+1)) && pairs.TryGetValue((tail,At(i)),out combined))
                { tail=combined; i++; }
                ending=Final.IndexOf(tail);
            }
            result.Append((char)(0xac00+(onset*21+Medial.IndexOf(vowel))*28+ending));
        }
        return result.ToString();
    }
}
