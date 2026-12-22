namespace Cotabby.Core.Correction;

/// <summary>
/// Classic English misspellings with one unambiguous fix. The Rust retype engine leaves most of
/// them alone, because they are typed often enough to look like real words, so they are looked up
/// once it has found nothing. The table comes from retype and shipped in 0.8.7 to 0.8.9.
/// </summary>
internal static class CommonMisspellings
{
    private static readonly Dictionary<string, string> Fixes = new(StringComparer.Ordinal)
    {
        ["aafaik"] = "afaik",
        ["aasap"] = "asap",
        ["accomodate"] = "accommodate",
        ["achievment"] = "achievement",
        ["adress"] = "address",
        ["afaikk"] = "afaik",
        ["agressive"] = "aggressive",
        ["apparantly"] = "apparently",
        ["arguement"] = "argument",
        ["becuase"] = "because",
        ["begining"] = "beginning",
        ["buisness"] = "business",
        ["bussiness"] = "business",
        ["clouflare"] = "cloudflare",
        ["comming"] = "coming",
        ["commited"] = "committed",
        ["commitee"] = "committee",
        ["concious"] = "conscious",
        ["definately"] = "definitely",
        ["definitly"] = "definitely",
        ["developement"] = "development",
        ["dilema"] = "dilemma",
        ["dillema"] = "dilemma",
        ["disapoint"] = "disappoint",
        ["disapointed"] = "disappointed",
        ["dissapeared"] = "disappeared",
        ["dissappear"] = "disappear",
        ["embarass"] = "embarrass",
        ["embarassing"] = "embarrassing",
        ["enviroment"] = "environment",
        ["exagerate"] = "exaggerate",
        ["existance"] = "existence",
        ["ffwiw"] = "fwiw",
        ["foriegn"] = "foreign",
        ["freind"] = "friend",
        ["gaurantee"] = "guarantee",
        ["goverment"] = "government",
        ["guarentee"] = "guarantee",
        ["harrass"] = "harass",
        ["harrassment"] = "harassment",
        ["iiirc"] = "iirc",
        ["iiiuc"] = "iiuc",
        ["iimho"] = "imho",
        ["immediatly"] = "immediately",
        ["independant"] = "independent",
        ["knowledgable"] = "knowledgeable",
        ["llmao"] = "lmao",
        ["maintainance"] = "maintenance",
        ["maintenace"] = "maintenance",
        ["maintenence"] = "maintenance",
        ["managment"] = "management",
        ["milennium"] = "millennium",
        ["millenium"] = "millennium",
        ["mispell"] = "misspell",
        ["mispelled"] = "misspelled",
        ["necesary"] = "necessary",
        ["neccessary"] = "necessary",
        ["noticable"] = "noticeable",
        ["occassion"] = "occasion",
        ["occassionally"] = "occasionally",
        ["occured"] = "occurred",
        ["occurence"] = "occurrence",
        ["occuring"] = "occurring",
        ["occurrance"] = "occurrence",
        ["persistant"] = "persistent",
        ["persue"] = "pursue",
        ["posession"] = "possession",
        ["poweful"] = "powerful",
        ["prefered"] = "preferred",
        ["priviledge"] = "privilege",
        ["profesional"] = "professional",
        ["publically"] = "publicly",
        ["realy"] = "really",
        ["reccommend"] = "recommend",
        ["recieve"] = "receive",
        ["recieved"] = "received",
        ["recieving"] = "receiving",
        ["recomend"] = "recommend",
        ["refered"] = "referred",
        ["restaraunt"] = "restaurant",
        ["seperate"] = "separate",
        ["seperated"] = "separated",
        ["seperately"] = "separately",
        ["succeded"] = "succeeded",
        ["succesful"] = "successful",
        ["succinet"] = "succinct",
        ["sucessful"] = "successful",
        ["suprise"] = "surprise",
        ["suprised"] = "surprised",
        ["thier"] = "their",
        ["thse"] = "these",
        ["tommorrow"] = "tomorrow",
        ["tomorow"] = "tomorrow",
        ["trully"] = "truly",
        ["ture"] = "true",
        ["untill"] = "until",
        ["verificable"] = "verifiable",
        ["wierd"] = "weird",
        ["writting"] = "writing",
    };

    /// <summary>
    /// The fix for <paramref name="word"/> in the same casing, or null. Only lowercase and
    /// Title-case words match, so acronyms and identifiers are left alone.
    /// </summary>
    public static string? FixFor(string word)
    {
        if (word.Length == 0) return null;
        bool isTitle = char.IsAsciiLetterUpper(word[0]);
        string lower = isTitle ? char.ToLowerInvariant(word[0]) + word[1..] : word;
        // "Ture" is a name.
        if (!Fixes.TryGetValue(lower, out string? spelled) || (isTitle && lower == "ture")) return null;
        return isTitle ? char.ToUpperInvariant(spelled[0]) + spelled[1..] : spelled;
    }
}
