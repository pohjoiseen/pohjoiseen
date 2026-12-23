using System.Text;
using System.Text.RegularExpressions;

namespace Fennica3;

/// <summary>
/// Puts non-breaking spaces into HTML, so that numbers are not separated from what they count, abbreviations and
/// initials from what they belong to, etc.  Rules are mostly for Russian.
///
/// Works on words, not on HTML as a string: for every two adjacent words, <see cref="IsBound"/> decides whether a line
/// break between them is allowed.  Inline tags are looked through ("длина &lt;b&gt;5&lt;/b&gt; км"), block tags separate text.
/// Tags themselves (attributes) and code are never touched, and neither are non-breaking spaces already in the text.
/// </summary>
public static partial class Typography
{
    private const char Nbsp = '\u00a0';
    private const char Boundary = '\ue000';  // private use character, stands for a block tag in extracted text

    /// <summary>
    /// A word split into punctuation around it and the word itself: "(ок." is "(", "ок", ".".
    /// </summary>
    private readonly record struct Word(string Lead, string Core, string Trail)
    {
        public bool IsNumber { get; } = NumberRegex().IsMatch(Core);
        public bool IsRoman { get; } = Core.Length > 0 && RomanRegex().IsMatch(Core);
        public bool IsAbbreviation => Trail == ".";
        public bool StartsLower => Core.Length > 0 && char.IsLower(Core[0]);
        public bool StartsUpper => Core.Length > 0 && char.IsUpper(Core[0]);
        public bool IsSingleLetter => Core.Length == 1 && char.IsLetter(Core[0]);
    }

    /// <summary>
    /// Replace spaces in HTML with non-breaking ones where needed.
    /// </summary>
    /// <param name="html">HTML as string</param>
    /// <param name="language">Language of the content</param>
    public static string AddNonBreakingSpaces(string html, string language)
    {
        // extract text, remembering where in HTML each character comes from
        var text = new StringBuilder(html.Length);
        var positions = new List<int>(html.Length);
        var position = 0;
        foreach (Match match in MarkupRegex().Matches(html))
        {
            AddText(match.Index);
            if (!InlineTagRegex().IsMatch(match.Value))
            {
                text.Append(Boundary);
                positions.Add(match.Index);
            }
            position = match.Index + match.Length;
        }
        AddText(html.Length);

        var matches = WordRegex().Matches(text.ToString());
        var words = matches.Select(m => Parse(m.Value)).ToList();

        // whitespace between two bound words (may be several characters, e.g. a line break with spaces, possibly
        // with tags in between): the first one is replaced, others are dropped
        var output = new StringBuilder(html);
        for (var i = words.Count - 2; i >= 0; i--)
        {
            var (start, end) = (matches[i].Index + matches[i].Length, matches[i + 1].Index);
            var breakable = true;
            for (var k = start; k < end; k++)
            {
                breakable &= text[k] is ' ' or '\n' or '\r' or '\t';
            }
            if (!breakable || !IsBound(words, i, language))
            {
                continue;
            }

            for (var k = end - 1; k > start; k--)
            {
                output.Remove(positions[k], 1);
            }
            output[positions[start]] = Nbsp;
        }

        return output.ToString();

        void AddText(int until)
        {
            for (; position < until; position++)
            {
                text.Append(html[position]);
                positions.Add(position);
            }
        }
    }

    private static Word Parse(string value)
    {
        var core = value.TrimStart('(', '[', '«', '„', '“', '"', '\'').TrimEnd('.', ',', ';', ':', '!', '?', '…', ')', ']', '»', '”', '“', '"', '\'');
        var start = core.Length == 0 ? 0 : value.IndexOf(core, StringComparison.Ordinal);
        return new Word(value[..start], core, value[(start + core.Length)..]);
    }

    /// <summary>
    /// Whether there must be no line break between a word and the next one.
    /// </summary>
    private static bool IsBound(List<Word> words, int i, string language)
    {
        var (word, next) = (words[i], words[i + 1]);

        // dash never begins a line
        if (next.Core is "—" or "–")
        {
            return true;
        }

        return IsBoundToNumber(words, i, language) || IsBoundToCounted(words, i) || IsBoundAbbreviation(words, i, word, next);
    }

    /// <summary>
    /// Word before a number: "в 1550", "трасса 4", "Пётр I".  Not across punctuation, so not if a sentence
    /// begins with the number.  If the number is already bound to what follows it ("длиной 113 км"), only short words are
    /// bound to it, otherwise it would get too long; a number is never left alone though.
    /// </summary>
    private static bool IsBoundToNumber(List<Word> words, int i, string language)
    {
        var (word, next) = (words[i], words[i + 1]);
        if (next.Lead != "" || !(next.IsNumber || next.IsRoman) || word.Core == "")
        {
            return false;
        }

        // "I" in English is mostly not a number
        if (next.Core == "I" && language == "en")
        {
            return false;
        }

        // № 5, § 17, € 100
        if (word.Trail == "" && word.Core is "№" or "§" or "€" or "$" or "£" or "+" or "±" or "~" or "≈")
        {
            return true;
        }

        if (!char.IsLetter(word.Core[^1]) || word.IsNumber || word.Trail.Any(c => c is not ('»' or '”' or '“' or '"')))
        {
            return false;
        }

        return word.Core.Length <= 3 || QualifierRegex().IsMatch(word.Core) ||
               i + 2 >= words.Count || !IsBoundToCounted(words, i + 1);
    }

    /// <summary>
    /// Number and what is counted: "12,5 км", "1550 году", "XIX век", "30 ноября", "5 матрёшек", "4 тыс. человек",
    /// also digits in groups ("1 800 000") and "2 x 3".
    /// </summary>
    private static bool IsBoundToCounted(List<Word> words, int i)
    {
        var (word, next) = (words[i], words[i + 1]);
        if (next.Lead != "" || next.Core == "")
        {
            return false;
        }

        var isMagnitude = i > 0 && MagnitudeRegex().IsMatch(word.Core) && words[i - 1] is { IsNumber: true, Trail: "" };
        if (isMagnitude ? word.Trail is not ("" or ".") : word.Trail != "")
        {
            return false;
        }

        // these are prepositions, unless abbreviated
        if (next.Core is "с" or "в" && !next.Trail.StartsWith('.'))
        {
            return false;
        }

        if (word.IsRoman)
        {
            return CenturyRegex().IsMatch(next.Core);
        }

        if (word.Core is "x" or "х" or "×")  // Latin, Cyrillic
        {
            return i > 0 && words[i - 1].IsNumber && next.IsNumber;
        }

        if (!word.IsNumber && !isMagnitude)
        {
            return false;
        }

        if (word.IsNumber)
        {
            if (IsDigitGroup(words, i) || next.Core is "x" or "х" or "×" && i + 2 < words.Count && words[i + 2].IsNumber)
            {
                return true;
            }

            if (MagnitudeRegex().IsMatch(next.Core))
            {
                return true;
            }
        }

        // "5 тыс. Людей" is another sentence
        if (word.IsAbbreviation && !next.StartsLower)
        {
            return false;
        }

        if (UnitRegex().IsMatch(next.Core))
        {
            return true;
        }

        // Any other word: likely a noun or an adjective, unless the number is not a quantity (year, "трасса 4").
        // A wrong guess is harmless, so there's no need to be too precise
        return CountedRegex().IsMatch(next.Core) && !NotCountedRegex().IsMatch(next.Core) &&
               (isMagnitude || !YearRegex().IsMatch(word.Core) || i > 0 && QualifierRegex().IsMatch(words[i - 1].Core)) &&
               !(i > 0 && words[i - 1].Trail == "" && NumberedRegex().IsMatch(words[i - 1].Core));
    }

    /// <summary>
    /// "1 800", "+358 9 123 456".
    /// </summary>
    private static bool IsDigitGroup(List<Word> words, int i)
    {
        if (words[i + 1].Lead != "" || !words[i + 1].Core.All(char.IsAsciiDigit))
        {
            return false;
        }

        // phone number, look for its beginning
        for (var k = i; k >= 0 && words[k].Trail == "" && (words[k].Core.StartsWith('+') || words[k].Core.All(char.IsAsciiDigit)); k--)
        {
            if (words[k].Core is ['+', _, ..])
            {
                return true;
            }
        }

        // digits in groups of three, and the first one is shorter or the same
        return words[i].Core.Length <= 3 && words[i].Core.All(char.IsAsciiDigit) && words[i + 1].Core.Length == 3;
    }

    /// <summary>
    /// Abbreviations with what they belong to ("фин. Turku", "р. Кемийоки", "кв. км"), abbreviations of several words
    /// ("т. е."), initials ("К. Г. Маннергейм").
    /// </summary>
    private static bool IsBoundAbbreviation(List<Word> words, int i, Word word, Word next)
    {
        if (!word.IsAbbreviation || next.Core == "" || next.Lead.Contains('('))
        {
            // "и т. д.", "в т. ч.", "до н. э."
            return word is { Trail: "", Core: "и" or "в" or "до" } && next is { IsAbbreviation: true, Core: "т" or "н" } &&
                   i + 2 < words.Count && words[i + 2].IsSingleLetter;
        }

        // ("нас." might be also a pronoun in the end of a sentence)
        if (AbbreviationRegex().IsMatch(word.Core) || word.Core == "нас" && next.IsNumber)
        {
            return true;
        }

        if (!word.IsSingleLetter)
        {
            return false;
        }

        if (word.StartsLower)
        {
            // "т. е.", "н. э."; "т. н.", "т. е." also with the next word
            if (next is { IsSingleLetter: true, StartsLower: true } && next.Trail.StartsWith('.'))
            {
                return true;
            }
            if (word.Core is "н" or "е" or "к" && i > 0 && words[i - 1] is { Core: "т", IsAbbreviation: true })
            {
                return next.StartsLower;
            }

            // "г. Турку", "р. Кемийоки", but not "1918 г. Финляндия"
            return word.Core is "г" or "р" or "о" or "д" or "п" && next.StartsUpper &&
                   !(i > 0 && (words[i - 1].IsNumber || words[i - 1].IsRoman || words[i - 1].IsSingleLetter));
        }

        // Latin letter before Cyrillic is not an initial: "Николай I. Он", "диск C. Он"
        return next.StartsUpper && (IsCyrillic(word.Core[0]) || !IsCyrillic(next.Core[0]));
    }

    private static bool IsCyrillic(char c) => c is >= '\u0400' and <= '\u04ff';

    // comments, elements with content which is not text, and any other tags
    [GeneratedRegex("""<!--.*?-->|<(script|style|pre|code|textarea)\b.*?</\1>|<(?:"[^"]*"|'[^']*'|[^'">])*>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex MarkupRegex();

    [GeneratedRegex("^</?(a|abbr|b|cite|del|em|i|ins|mark|q|s|small|span|strong|sub|sup|u)[\\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex InlineTagRegex();

    [GeneratedRegex("[^\\s\ue000]+")]
    private static partial Regex WordRegex();

    // 5, 12,5, 1939-1945, 17:30, 1/3, 2+1, 2x510, +5, 1920-х, 5-й, 100-летие, 20%, 70°
    [GeneratedRegex(@"^[№§~≈±+−-]?\d+([.,:/+×xх–—-]+\d+)*(\p{L}{1,3}|[–-]\p{L}+)?[%‰°]?\+?$")]
    private static partial Regex NumberRegex();

    // only as large as centuries and monarchs need, otherwise it could be just some letters
    [GeneratedRegex("^X{0,3}(IX|IV|V?I{0,3})$")]
    private static partial Regex RomanRegex();

    // 1939, 1939-1945, 1920-х, 31.8.1997
    [GeneratedRegex("^(\\d+\\.\\d+\\.)?(1\\d|20)\\d\\d([–—-](\\d+|\\p{L}+))?$")]
    private static partial Regex YearRegex();

    [GeneratedRegex("^(век\\w*|вв?|ст|столети\\w*|тысячелети\\w*)$")]
    private static partial Regex CenturyRegex();

    [GeneratedRegex("^(тыс|тысяч\\w*|млн|миллион\\w*|млрд|миллиард\\w*)$")]
    private static partial Regex MagnitudeRegex();

    // units which are not caught by CountedRegex (short ones, not Cyrillic), or are also used with numbers looking like years
    [GeneratedRegex("""
        ^(сек|секунд\w*|мин|минут\w*|ч|час\w*|дн|дня|дней|день|сут|суток|нед|недел\w*|мес|месяц\w*|лет|г|гг|год\w*|век\w*|вв?|с|столети\w*|
        января|февраля|марта|апреля|мая|июня|июля|августа|сентября|октября|ноября|декабря|утра|вечера|ночи|
        [кдсм]?м[²³23]?|метр\w*|километр\w*|нм|миль|мил[ия]|га|гектар\w*|кв|куб|л|л/100|литр\w*|кг|кг/м[²³23]?|мг|т|тонн\w*|м/с|км/ч|
        [кмг]?вт([·*-]?ч)?|[км]?в|[кмг]?гц|[кмг]б|л\.\s?с|°[cс]?|%|‰|процент\w*|градус\w*|
        евро|€|\$|£|р|руб\w*|коп\w*|крон\w*|мар(ка|ки|ок|кам\w*)|долл\w*|фунт\w*|
        чел|чел\.?/кв|человек\w*|жител\w*|солдат\w*|шт|штук\w*|раза?|экз\w*|мест\w*|кварт\w*|этаж\w*|стр|
        [cdkm]?m[²³23]?|km/h|kg|ha|[km]?w|hz|kv|eur|euros?|sek|nok|dkk|isk|usd|fim|mk|years?|miles?|vuotta|vuoden|metriä|kilometriä)$
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex UnitRegex();

    [GeneratedRegex("^[а-яё][а-яё-]{2,11}$")]
    private static partial Regex CountedRegex();

    // frequent words after numbers which can't be counted
    [GeneratedRegex("""
        ^(или|для|под|над|при|про|без|через|после|перед|между|вдоль|около|вместо|против|кроме|включая|спустя|из-за|из-под|
        что|чтобы|как|когда|где|если|хотя|так|там|тут|здесь|сюда|туда|тогда|потом|сейчас|теперь|уже|ещё|еще|даже|только|лишь|
        тоже|также|однако|поэтому|потому|затем|снова|вроде|конечно|правда|наконец|именно|впервые|фактически|изначально|
        можно|нужно|есть|нет|был|была|было|были|будет|стал|стала|стало|стали|она|оно|они|его|ему|ним|них|мне|мной|нас|нам|
        это|этот|эта|эти|этого|этой|том|того|той|все|всё|всего|более|менее|сам|сама|само|сами|котор\w+|
        обратно|рядом|дальше|почти|примерно|прямо|вообще|иногда|всегда|далее|вместе)$
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex NotCountedRegex();

    // numbers after these are not quantities
    [GeneratedRegex("^(трасс|дорог|шоссе|маршрут|автобус|трамва|поезд|номер|дом|глав|фото|участ(ок|ке|ка)$|станци[яию]$|№)", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedRegex();

    // longer words before a number, still too close to be separated from it
    [GeneratedRegex("^(около|более|менее|свыше|почти|всего|лишь|целых|через|после|между|перед|номер)$", RegexOptions.IgnoreCase)]
    private static partial Regex QualifierRegex();

    [GeneratedRegex("""
        ^(фин|швед|шв|норв|дат|эст|нем|англ|рус|исл|лат|саам|карел|букв|т\.н|т\.е|т\.к|ок|им|ул|пр|пл|наб|св|пос|дер|оз|гос|
        нац|общ|напр|стр|рис|илл|(чел\.?/)?кв|куб)$
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex AbbreviationRegex();
}
