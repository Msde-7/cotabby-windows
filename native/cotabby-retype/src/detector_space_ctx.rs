//! Space-shift, missing-space, and contextual typo heuristics ported from Python `retype/detector.py`
//! and `retype/context_lm.py`.
//!
//! Public entrypoints (all taking `&LanguageDetector`):
//! - [`suggest_missing_space_typo`]
//! - [`suggest_space_shift_typo`]
//! - [`suggest_context_typo`]
//! - [`suggest_trigram_context_typo`]

use rustc_hash::{FxHashMap, FxHashSet};

use crate::context_lm::ContextGRULM;
use crate::detector::{LanguageDetector, TypoDecision};
use crate::keyboard_align::{alphabet_chars, key_distance, keyboard_align};
use crate::keycodes::{render_keystrokes, string_to_keystrokes, KeyStroke, Layout};
use crate::typo_model::{best_missing_space_split, is_valid_morph_form};

// ============================================================================
// Constants & Lookup Tables
// ============================================================================

const NON_PROSE_CHARS: &str = "0123456789_@=+*&|$#%^~\\<>";
const OUTER_LEAD_US: &str = "([\"{'";
const OUTER_LEAD_IL: &str = "([\"{";
const OUTER_TRAIL_US: &str = ".,!?;:)]}\"'";
const OUTER_TRAIL_IL: &str = ".,!?;:)]}\"";
const HEBREW_SOFIT: &[char] = &['ך', 'ם', 'ן', 'ף', 'ץ'];

const TECH_COMPOUND_SUFFIXES: &[&str] = &[
    "db", "js", "sql", "api", "cli", "sdk", "gpu", "cpu", "llm", "mcp",
];

const EN_SPACED_NT_STEMS: &[&str] = &[
    "can", "don", "won", "didn", "doesn", "isn", "aren", "wasn", "weren", "haven", "hasn", "hadn",
    "shouldn", "couldn", "wouldn",
];

const EN_SPACE_MERGE_PAIRS: &[(&str, &str)] = &[
    ("t", "he"),
    ("th", "e"),
    ("t", "hat"),
    ("t", "his"),
    ("t", "hey"),
    ("t", "here"),
    ("t", "hem"),
    ("t", "hen"),
    ("h", "ave"),
    ("w", "ill"),
    ("w", "hat"),
    ("w", "ho"),
    ("m", "ore"),
    ("s", "ome"),
    ("f", "rom"),
    ("b", "ut"),
    ("n", "ot"),
    ("o", "ut"),
    ("y", "ou"),
    ("a", "nd"),
];

const EN_SPLIT_LEFT: &[&str] = &[
    "the", "this", "that", "these", "those", "and", "but", "because", "while", "where", "when",
    "what", "which", "who", "why", "how", "with", "from", "about", "are", "was", "were", "have",
    "has", "had", "will", "would", "could", "should", "can", "did", "does", "not", "they", "them",
    "their", "you", "your", "our", "we", "she", "he", "it", "there", "here", "just", "also",
    "then", "than",
];

const EN_SPLIT_RIGHT: &[&str] = &[
    "the", "this", "that", "these", "those", "and", "but", "because", "while", "where", "when",
    "what", "which", "who", "why", "how", "with", "from", "about", "is", "are", "was", "were",
    "have", "has", "had", "will", "would", "could", "should", "can", "did", "does", "not", "they",
    "them", "their", "you", "your", "our", "we", "she", "he", "it", "there", "here", "just",
    "also", "then", "than",
];

const EN_FUNC_BOTH_EXTRA: &[&str] = &[
    "is", "of", "for", "in", "on", "to", "at", "by", "as", "or", "if", "so", "do", "be", "am", "an",
];

const EN_DEMONSTRATIVES: &[&str] = &["this", "that", "these", "those"];

const EN_VERB_TO_STEMS: &[&str] = &[
    "want", "have", "going", "need", "try", "tried", "trying", "used", "able", "like", "love",
    "hate", "hope", "plan", "seem", "start", "begin", "continue", "decide", "forget", "learn",
    "manage", "offer", "prefer", "promise", "refuse", "remember", "tend", "wait", "wish", "back",
    "next", "close", "due", "ready", "happy", "glad", "sorry", "easy", "hard", "good", "nice",
    "go", "get", "got", "come", "came", "talk", "speak", "listen", "look", "send", "give", "add",
    "move", "switch", "change", "turn", "return", "connect", "link", "point", "apply", "agree",
    "refer", "reply", "respond",
];

const EN_SPLIT_BLOCK: &[&str] = &[
    "init", "into", "onto", "also", "todo", "foreach", "forall", "forbid", "forget", "format",
    "former", "cannot", "within", "without", "whois", "notmuch", "aboutface", "theirself",
    "heretofore", "whereupon", "thereupon", "hereafter", "thereafter", "wherein", "therein",
    "herein", "whereof", "thereof", "hereof", "whereby", "thereby", "hereby", "whereat",
    "thereat", "whereon", "hereabout", "thereabout", "wherewith", "herewith", "therewith",
    "hereto", "thereto", "whatnot", "whoso", "outdoes", "overdoes", "itself", "himself",
    "herself", "yourself", "myself", "ourselves", "themselves", "somewhat", "someone",
    "something", "somewhere", "anyone", "anything", "anywhere", "everyone", "everything",
    "everywhere", "nobody", "nothing", "nowhere", "whatever", "however", "whenever", "wherever",
    "whoever", "whichever", "therefore", "otherwise", "meanwhile", "throughout", "another",
    "already", "always", "almost", "although", "alright", "anyway", "behave", "became", "become",
    "before", "behind", "belong", "beside", "beyond", "inasmuch",
];

const EN_ADVERB_PREFIXES: &[&str] = &[
    "really", "very", "actually", "probably", "definitely", "usually", "completely", "totally",
    "literally", "quite", "almost", "always", "already",
];

const EN_SPLIT_TRAILING_A: &[&str] = &[
    "seea", "havea", "makea", "takea", "usea", "froma", "witha", "needa", "finda", "givea",
];

const EN_SPLIT_LEADING_I: &[&str] = &[
    "isee", "ihave", "iwas", "iwant", "ineed", "ithink", "iknow", "iwill", "iwould", "ishould",
    "icould",
];

const EN_LOWER_ACRONYM_TARGETS: &[&str] = &["ptal", "lgtm", "tldr"];

const EN_LATIN_ABBR_CODE_PREV: &[&str] = &[
    "return", "yield", "import", "from", "for", "del", "global", "nonlocal", "let", "var", "const",
    "int", "float", "double", "char", "bool", "void", "auto", "def", "class", "struct", "enum",
    "select", "where", "print", "echo", "local", "export", "unset", "read", "set", "with",
    "except",
];

const HE_LETTER_INDEX_PREV: &[&str] = &[
    "סעיף", "עמוד", "אות", "פרק", "שורה", "טור", "סדרה", "תרגיל", "שאלה", "משימה", "מספר",
];

const HE_BEMEAT_COMPLEMENT_WORDS: &[&str] = &[
    "אחוז", "האחוז", "אלף", "האלף", "מיליון", "מיליארד", "שקל", "השקל", "דולר", "הדולר", "יורו",
    "מטר", "המטר", "קילו", "גרם", "סנט", "המאה", "השנה", "שנה", "העשרים",
];

const EN_LEAD_ECHO_ED_PREV: &[&str] = &[
    "i", "we", "you", "they", "he", "she", "it", "who", "that", "just", "already", "also", "never",
    "still", "finally", "actually", "really", "recently", "almost", "have", "has", "had", "been",
    "was", "were", "got", "get", "gets",
];

const EN_TOP2_FUNCS: &[&str] = &[
    "to", "of", "in", "is", "it", "on", "as", "at", "be", "we", "he", "by", "or", "an", "my", "so",
    "up", "if", "no", "do", "go", "me", "us",
];

fn lookup_en_common_misspelling(word: &str) -> Option<&'static str> {
    Some(match word {
        "aafaik" => "afaik",
        "aasap" => "asap",
        "accomodate" => "accommodate",
        "achievment" => "achievement",
        "adress" => "address",
        "afaikk" => "afaik",
        "agressive" => "aggressive",
        "apparantly" => "apparently",
        "arguement" => "argument",
        "becuase" => "because",
        "begining" => "beginning",
        "buisness" | "bussiness" => "business",
        "clouflare" => "cloudflare",
        "comming" => "coming",
        "commited" => "committed",
        "commitee" => "committee",
        "concious" => "conscious",
        "definately" | "definitly" => "definitely",
        "developement" => "development",
        "dilema" | "dillema" => "dilemma",
        "disapoint" => "disappoint",
        "disapointed" => "disappointed",
        "dissapeared" => "disappeared",
        "dissappear" => "disappear",
        "embarass" => "embarrass",
        "embarassing" => "embarrassing",
        "enviroment" => "environment",
        "exagerate" => "exaggerate",
        "existance" => "existence",
        "ffwiw" => "fwiw",
        "foriegn" => "foreign",
        "freind" => "friend",
        "gaurantee" | "guarentee" => "guarantee",
        "goverment" => "government",
        "harrass" => "harass",
        "harrassment" => "harassment",
        "iiirc" => "iirc",
        "iiiuc" => "iiuc",
        "iimho" => "imho",
        "immediatly" => "immediately",
        "independant" => "independent",
        "knowledgable" => "knowledgeable",
        "llmao" => "lmao",
        "maintainance" | "maintenace" | "maintenence" => "maintenance",
        "managment" => "management",
        "milennium" | "millenium" => "millennium",
        "mispell" => "misspell",
        "mispelled" => "misspelled",
        "necesary" | "neccessary" => "necessary",
        "noticable" => "noticeable",
        "occassion" => "occasion",
        "occassionally" => "occasionally",
        "occured" => "occurred",
        "occurence" | "occurrance" => "occurrence",
        "occuring" => "occurring",
        "persistant" => "persistent",
        "persue" => "pursue",
        "posession" => "possession",
        "poweful" => "powerful",
        "prefered" => "preferred",
        "priviledge" => "privilege",
        "profesional" => "professional",
        "publically" => "publicly",
        "realy" => "really",
        "reccommend" | "recomend" => "recommend",
        "recieve" => "receive",
        "recieved" => "received",
        "recieving" => "receiving",
        "refered" => "referred",
        "restaraunt" => "restaurant",
        "seperate" => "separate",
        "seperated" => "separated",
        "seperately" => "separately",
        "succeded" => "succeeded",
        "succesful" | "sucessful" => "successful",
        "succinet" => "succinct",
        "suprise" => "surprise",
        "suprised" => "surprised",
        "thier" => "their",
        "thse" => "these",
        "tommorrow" | "tomorow" => "tomorrow",
        "trully" => "truly",
        "ture" => "true",
        "untill" => "until",
        "verificable" => "verifiable",
        "wierd" => "weird",
        "writting" => "writing",
        _ => return None,
    })
}

fn is_en_func_both(w: &str) -> bool {
    EN_SPLIT_LEFT.contains(&w) || EN_FUNC_BOTH_EXTRA.contains(&w)
}

fn he_sofit_to_medial(ch: char) -> Option<char> {
    Some(match ch {
        'ך' => 'כ',
        'ם' => 'מ',
        'ן' => 'נ',
        'ף' => 'פ',
        'ץ' => 'צ',
        _ => return None,
    })
}

fn is_he_sofit(ch: char) -> bool {
    HEBREW_SOFIT.contains(&ch)
}

fn is_he_letter(ch: char) -> bool {
    ('\u{05d0}'..='\u{05ea}').contains(&ch)
}

fn il_sofit_adj_non_sofit(sofit: char) -> Vec<char> {
    let mut out = Vec::new();
    for ch in alphabet_chars(Layout::Il).chars() {
        if !is_he_sofit(ch) && key_distance(sofit, ch, Layout::Il) <= 1.25 {
            out.push(ch);
        }
    }
    out
}

// Context lookbehind tables (EN)
fn en_ctx_after_prev(l2: &str, l1: &str) -> Option<&'static str> {
    match l2 {
        "thnk" => {
            if matches!(
                l1,
                "i" | "we" | "you" | "they" | "don't" | "didn't" | "can't" | "cannot" | "would"
                    | "should" | "will" | "might" | "may" | "must" | "just" | "really" | "still"
                    | "also" | "always" | "never" | "even" | "only" | "to" | "not"
            ) {
                return Some("think");
            }
        }
        "thinkg" => {
            if matches!(
                l1,
                "i" | "we" | "you" | "they" | "don't" | "didn't" | "can't" | "cannot" | "would"
                    | "should" | "will" | "might" | "may" | "must" | "to"
            ) {
                return Some("think");
            }
            if matches!(
                l1,
                "a" | "the" | "this" | "that" | "one" | "some" | "any" | "every" | "each"
                    | "same" | "only" | "other" | "another" | "good" | "bad" | "great" | "best"
                    | "worst" | "whole" | "first" | "last" | "next" | "main" | "big" | "weird"
            ) {
                return Some("thing");
            }
        }
        "fadt" => {
            if matches!(
                l1,
                "as" | "so" | "too" | "very" | "really" | "pretty" | "super" | "how" | "type"
                    | "typing" | "run" | "running" | "move" | "moving" | "go" | "going"
            ) {
                return Some("fast");
            }
            if matches!(l1, "in" | "the" | "a" | "this" | "that") {
                return Some("fact");
            }
        }
        "onf" => {
            if matches!(
                l1,
                "beginning" | "end" | "middle" | "top" | "bottom" | "front" | "back" | "side"
                    | "part" | "parts" | "kind" | "kinds" | "sort" | "sorts" | "lot" | "lots"
                    | "out" | "most" | "some" | "all" | "none" | "one" | "both" | "each" | "half"
                    | "instead" | "because" | "full" | "aware" | "tired" | "sure" | "proud"
                    | "afraid" | "list" | "number" | "set" | "pair" | "group" | "couple" | "rest"
                    | "way" | "size" | "cost" | "price" | "rate" | "level" | "state" | "case"
                    | "point" | "sense" | "lack" | "loss" | "type" | "types" | "time" | "years"
                    | "days" | "weeks"
            ) {
                return Some("of");
            }
        }
        "loko" if matches!(l1, "u" | "you") => return Some("look"),
        "fromp" if l1 == "this" => return Some("from"),
        "ata" if l1 == "one" => return Some("at a"),
        "vwindow" if l1 == "hour" => return Some("window"),
        "egenerate" if l1 == "good" => return Some("regenerate"),
        "fomr" if l1 == "club" => return Some("from"),
        "fater" if l1 == "appear" => return Some("after"),
        "fromally" if l1 == "is" => return Some("formally"),
        "odnnt" if l1 == "i" => return Some("don't"),
        "emila" => {
            if matches!(
                l1,
                "an" | "via" | "unread" | "incoming" | "confirmation" | "verification"
                    | "notification" | "spam" | "phishing" | "forwarded"
            ) {
                return Some("email");
            }
        }
        "yu" => {
            if matches!(
                l1,
                "for" | "thank" | "thanks" | "do" | "did" | "can" | "could" | "would" | "should"
                    | "will" | "are" | "were" | "if" | "when" | "so" | "hope" | "see" | "tell"
                    | "give" | "send" | "help" | "miss" | "love" | "hate" | "ask" | "asked"
                    | "told" | "gave" | "sent" | "with" | "about" | "to" | "before" | "after"
                    | "how" | "why" | "what" | "where" | "who" | "unless" | "until" | "because"
            ) {
                return Some("you");
            }
        }
        "ou" => {
            if matches!(
                l1,
                "thank" | "thanks" | "do" | "did" | "can" | "could" | "would" | "should" | "will"
                    | "hope" | "miss" | "love" | "hate" | "told" | "unless" | "until" | "because"
            ) {
                return Some("you");
            }
        }
        "se" => {
            if matches!(
                l1,
                "i" | "we" | "you" | "they" | "can" | "can't" | "cannot" | "don't" | "didn't"
                    | "will" | "won't" | "would" | "could" | "should" | "let's" | "might" | "may"
                    | "must" | "ever" | "never" | "always" | "also" | "just" | "still" | "go"
                    | "come"
            ) {
                return Some("see");
            }
        }
        "tis" => {
            if matches!(
                l1,
                "in" | "on" | "of" | "for" | "with" | "to" | "at" | "from" | "by" | "about"
                    | "into" | "like" | "as" | "is" | "was" | "are" | "were" | "do" | "did"
                    | "does" | "make" | "made" | "see" | "fix" | "use" | "using" | "check" | "test"
                    | "try" | "handle" | "change" | "update" | "get" | "got" | "need" | "want"
                    | "know" | "think" | "read" | "write" | "open" | "close" | "run" | "not"
                    | "all"
            ) {
                return Some("this");
            }
        }
        "tst" => {
            if matches!(
                l1,
                "i'll" | "we'll" | "you'll" | "they'll" | "he'll" | "she'll" | "it'll" | "let's"
                    | "can" | "can't" | "cannot" | "could" | "couldn't" | "will" | "won't"
                    | "would" | "wouldn't" | "should" | "shouldn't" | "must" | "might" | "may"
                    | "don't" | "didn't" | "doesn't" | "please" | "plz" | "gonna" | "wanna"
            ) {
                return Some("test");
            }
        }
        "bne" => {
            if matches!(
                l1,
                "will" | "won't" | "would" | "wouldn't" | "should" | "shouldn't" | "could"
                    | "couldn't" | "can" | "can't" | "cannot" | "might" | "may" | "must" | "shall"
                    | "gonna" | "i'll" | "we'll" | "you'll" | "they'll" | "he'll" | "she'll"
                    | "it'll" | "that'll" | "there'll"
            ) {
                return Some("be");
            }
        }
        "iu" if matches!(l1, "may" | "do" | "did" | "am") => return Some("i"),
        "neded" => {
            if matches!(
                l1,
                "if" | "as" | "when" | "whenever" | "where" | "wherever" | "unless" | "until"
                    | "not" | "still" | "only" | "more" | "less" | "really" | "actually" | "badly"
                    | "desperately" | "urgently" | "strictly" | "also" | "no" | "longer"
            ) {
                return Some("needed");
            }
        }
        "prpose" => {
            if matches!(
                l1,
                "to" | "can" | "can't" | "cannot" | "could" | "couldn't" | "will" | "won't"
                    | "would" | "wouldn't" | "should" | "shouldn't" | "might" | "may" | "must"
                    | "i" | "we" | "you" | "they" | "don't" | "didn't" | "let's" | "i'll" | "we'll"
                    | "they'll" | "you'll" | "i'd" | "we'd" | "also" | "just"
            ) {
                return Some("propose");
            }
            if matches!(
                l1,
                "the" | "a" | "on" | "for" | "main" | "sole" | "only" | "primary" | "real" | "true"
                    | "this" | "that" | "its" | "my" | "our" | "your" | "their" | "his" | "her"
                    | "whose" | "what" | "no" | "any" | "same" | "whole" | "entire" | "general"
                    | "specific" | "exact" | "actual" | "single" | "dual"
            ) {
                return Some("purpose");
            }
        }
        "oto" => {
            if matches!(
                l1,
                "it's" | "that's" | "i'm" | "you're" | "we're" | "they're" | "he's" | "she's"
                    | "way" | "far" | "me" | "not" | "bit" | "little" | "almost" | "slightly"
                    | "is" | "was" | "are" | "were" | "be" | "been" | "being" | "seems" | "feels"
                    | "looks" | "sounds" | "gets" | "got" | "getting" | "become" | "becomes"
                    | "becoming" | "still" | "just" | "already" | "probably" | "maybe"
                    | "definitely" | "really" | "pretty"
            ) {
                return Some("too");
            }
        }
        "repots" if l1 == "new" => return Some("reports"),
        "thianks" if matches!(l1, "ok" | "okay" | "many") => return Some("thanks"),
        "shoipping" if l1 == "grocery" => return Some("shopping"),
        "nelines" if matches!(l1, "two" | "three" | "multiple" | "extra" | "blank" | "empty") => {
            return Some("newlines")
        }
        "coed" => {
            if matches!(
                l1,
                "source" | "python" | "rust" | "javascript" | "typescript" | "sql" | "html" | "css"
                    | "exit" | "error" | "status" | "zip" | "area" | "qr" | "promo" | "coupon"
                    | "access" | "verification" | "cheat" | "morse" | "dress" | "write" | "writing"
                    | "push" | "pushing" | "review" | "reviewing" | "commit" | "debug"
                    | "debugging" | "refactor" | "refactoring" | "generate" | "generated"
            ) {
                return Some("code");
            }
        }
        "ware" if l1 == "how" => return Some("are"),
        "textent" => {
            if matches!(
                l1,
                "the" | "some" | "what" | "such" | "that" | "certain" | "full" | "large" | "great"
                    | "same" | "greater" | "lesser" | "any"
            ) {
                return Some("extent");
            }
        }
        "godo" => {
            if matches!(
                l1,
                "sounds" | "looks" | "feels" | "seems" | "very" | "pretty" | "really" | "so"
                    | "too" | "all"
            ) {
                return Some("good");
            }
        }
        _ => {}
    }
    None
}

// Context lookahead tables (EN)
fn en_ctx_before_next(l1: &str, l2: &str) -> Option<&'static str> {
    match l1 {
        "i" if l2 == "any" => return Some("if"),
        "hwo" if l2 == "much" => return Some("how"),
        "muc" if l2 == "better" => return Some("much"),
        "thnk" => {
            if matches!(
                l2,
                "you" | "god" | "goodness" | "him" | "her" | "them" | "everyone"
            ) {
                return Some("thank");
            }
            if matches!(
                l2,
                "about" | "that" | "so" | "it" | "it's" | "this" | "we" | "i" | "they" | "he"
                    | "she" | "of" | "through" | "twice" | "back" | "ahead"
            ) {
                return Some("think");
            }
        }
        "thinkg" => {
            if matches!(
                l2,
                "about" | "that" | "so" | "we" | "i" | "they" | "he" | "she" | "it's" | "of"
            ) {
                return Some("think");
            }
            if matches!(l2, "is" | "was") {
                return Some("thing");
            }
        }
        "fadt" => {
            if matches!(l2, "as" | "enough") {
                return Some("fast");
            }
            if matches!(l2, "that" | "is" | "was") {
                return Some("fact");
            }
        }
        "amd" => {
            if matches!(
                l2,
                "the" | "a" | "an" | "i" | "we" | "they" | "it" | "it's" | "this" | "that"
                    | "these" | "those" | "if" | "when" | "while" | "then" | "there" | "here"
                    | "not" | "what" | "how" | "why" | "where"
            ) {
                return Some("and");
            }
        }
        "som" => {
            if matches!(
                l2,
                "now" | "i" | "we" | "you" | "they" | "he" | "she" | "it" | "it's" | "that" | "if"
                    | "when" | "while" | "let's" | "far" | "much" | "many" | "good" | "fast"
                    | "well" | "basically" | "please" | "just" | "yeah" | "yes" | "no" | "don't"
                    | "didn't" | "can't" | "won't" | "maybe" | "hopefully" | "probably"
            ) {
                return Some("so");
            }
            if matches!(
                l2,
                "of" | "more" | "other" | "others" | "people" | "things" | "stuff" | "time"
                    | "times" | "way" | "ways" | "kind" | "sort" | "work" | "code" | "bugs"
                    | "issues" | "reports" | "tests" | "examples"
            ) {
                return Some("some");
            }
        }
        "yu" => {
            if matches!(
                l2,
                "can" | "could" | "would" | "should" | "will" | "are" | "were" | "have" | "had"
                    | "do" | "did" | "don't" | "didn't" | "can't" | "won't" | "want" | "need"
                    | "know" | "think" | "see" | "get" | "got" | "like" | "just" | "guys" | "all"
                    | "still" | "also" | "mean" | "say" | "said" | "try" | "tried"
            ) {
                return Some("you");
            }
        }
        "ou" => {
            if matches!(
                l2,
                "can" | "could" | "would" | "should" | "are" | "were" | "have" | "had" | "do"
                    | "did" | "don't" | "didn't" | "can't" | "won't" | "shouldn't" | "wouldn't"
                    | "couldn't" | "haven't" | "aren't" | "want" | "know" | "think"
            ) {
                return Some("you");
            }
        }
        "si" => {
            if matches!(
                l2,
                "this" | "that" | "it" | "it's" | "there" | "here" | "the" | "a" | "an" | "not"
                    | "he" | "she" | "my" | "your" | "our" | "their" | "what" | "who" | "where"
                    | "when" | "why" | "how" | "going" | "working" | "running" | "still"
                    | "already" | "really" | "just" | "very" | "too" | "better" | "worse" | "ready"
                    | "done" | "down" | "up" | "fine" | "good" | "great" | "bad" | "true" | "false"
                    | "wrong" | "right" | "possible" | "needed" | "necessary" | "available"
                    | "relevant" | "important"
            ) {
                return Some("is");
            }
        }
        "se" => {
            if matches!(
                l2,
                "if" | "what" | "how" | "why" | "where" | "who" | "whether" | "you" | "it" | "it's"
                    | "that" | "this" | "the" | "me" | "him" | "her" | "them" | "us" | "fit"
                    | "any" | "anything" | "everything" | "nothing" | "something"
            ) {
                return Some("see");
            }
        }
        "bne" => {
            if matches!(
                l2,
                "able" | "sure" | "careful" | "fine" | "good" | "great" | "nice" | "happy" | "glad"
                    | "ready" | "back" | "here" | "there" | "done" | "used" | "made" | "seen"
                    | "found" | "called" | "fixed" | "added" | "removed" | "updated" | "checked"
                    | "tested" | "safe" | "clear" | "better" | "worse" | "easier" | "harder"
                    | "faster" | "useful" | "helpful" | "enough" | "worth" | "free" | "open"
                    | "closed" | "available" | "possible" | "impossible" | "needed" | "required"
                    | "expected" | "allowed" | "aware" | "wrong" | "right" | "ok" | "okay" | "very"
                    | "really" | "too" | "so" | "more" | "less" | "pretty" | "quite"
            ) {
                return Some("be");
            }
        }
        "iu" => {
            if matches!(l2, "am" | "don't" | "haven't" | "think" | "want" | "need" | "know") {
                return Some("i");
            }
        }
        "oto" => {
            if matches!(
                l2,
                "much" | "many" | "hard" | "easy" | "fast" | "slow" | "long" | "short" | "big"
                    | "small" | "high" | "low" | "late" | "early" | "soon" | "far" | "close"
                    | "bad" | "good" | "great" | "hot" | "cold" | "heavy" | "light" | "loud"
                    | "quiet" | "dark" | "bright" | "old" | "young" | "busy" | "tired" | "few"
                    | "little" | "often" | "rare" | "expensive" | "cheap" | "complex"
                    | "complicated" | "difficult" | "simple" | "risky" | "strict" | "broad"
                    | "narrow" | "deep" | "wide" | "tight" | "weird" | "crazy" | "noisy" | "messy"
                    | "ugly" | "hacky" | "fragile" | "verbose" | "aggressive" | "annoying"
                    | "confusing" | "painful" | "dangerous" | "tricky" | "scary" | "boring"
                    | "hungry" | "full" | "empty" | "weak" | "strong" | "clean" | "dirty" | "vague"
                    | "similar" | "different" | "well"
            ) {
                return Some("too");
            }
        }
        "coed" => {
            if matches!(
                l2,
                "review" | "reviews" | "base" | "bases" | "quality" | "coverage" | "block"
                    | "blocks" | "snippet" | "snippets" | "changes" | "change" | "style" | "path"
                    | "paths" | "editor" | "completion" | "generation" | "smell" | "smells"
                    | "freeze" | "formatting" | "formatter" | "linter" | "linting" | "comment"
                    | "comments" | "execution" | "repo" | "repository"
            ) {
                return Some("code");
            }
        }
        _ => {}
    }
    None
}

// Context lookbehind tables (HE)
fn he_ctx_after_prev(l2: &str, l1: &str) -> Option<&'static str> {
    match l2 {
        "ראוה" => {
            if matches!(
                l1,
                "אני" | "אתה" | "את" | "הוא" | "היא" | "לא" | "גם" | "כבר" | "עוד" | "רק"
                    | "ממש" | "פשוט" | "תמיד" | "עדיין"
            ) {
                return Some("רואה");
            }
        }
        "שנאי" if l1 == "או" => return Some("שאני"),
        "נתוגמל" if l1 == "שלא" => return Some("מתוגמל"),
        "אוצה" => {
            if matches!(
                l1,
                "אני" | "אתה" | "את" | "הוא" | "היא" | "לא" | "גם" | "כבר" | "עוד" | "רק"
                    | "ממש" | "פשוט" | "תמיד" | "עדיין" | "מי" | "מה" | "למה" | "אם" | "שאני"
                    | "שאתה" | "שאת" | "שהוא" | "שהיא"
            ) {
                return Some("רוצה");
            }
        }
        "תקפידו" => {
            if matches!(
                l1,
                "את" | "במסגרת" | "מתוקף" | "בתום" | "במהלך" | "בזכות" | "בעקבות" | "בגלל"
                    | "סיום" | "מילוי"
            ) {
                return Some("תפקידו");
            }
        }
        "תשגידו" => {
            if matches!(
                l1,
                "מה" | "איך" | "מתי" | "איפה" | "כמה" | "כמו" | "לפני" | "אחרי" | "עד" | "ברגע"
                    | "כדי" | "רוצה"
            ) {
                return Some("שתגידו");
            }
        }
        "תשגיד" if matches!(l1, "מה" | "כדי" | "ברגע") => return Some("שתגיד"),
        "תשגידי" if matches!(l1, "מה" | "כדי" | "ברגע") => return Some("שתגידי"),
        _ => {}
    }
    None
}

// ============================================================================
// String / Script / Typo Helpers (UTF-8 / Char-Safe)
// ============================================================================

fn has_non_prose_char(s: &str) -> bool {
    s.chars().any(|c| NON_PROSE_CHARS.contains(c))
}

fn py_islower(s: &str) -> bool {
    let mut has_cased = false;
    for c in s.chars() {
        if c.is_uppercase() {
            return false;
        }
        if c.is_lowercase() {
            has_cased = true;
        }
    }
    has_cased
}

fn py_isupper(s: &str) -> bool {
    let mut has_cased = false;
    for c in s.chars() {
        if c.is_lowercase() {
            return false;
        }
        if c.is_uppercase() {
            has_cased = true;
        }
    }
    has_cased
}

fn is_title_case(s: &str) -> bool {
    let mut chars = s.chars();
    let Some(first) = chars.next() else {
        return false;
    };
    if !first.is_uppercase() {
        return false;
    }
    let rest: String = chars.collect();
    !rest.is_empty() && py_islower(&rest)
}

fn is_camel_case(text: &str) -> bool {
    let chars: Vec<char> = text.chars().collect();
    if chars.len() < 3 || py_islower(text) || py_isupper(text) {
        return false;
    }
    if is_title_case(text) {
        return false;
    }
    chars.iter().any(|c| c.is_ascii_lowercase())
        && chars[1..].iter().any(|c| c.is_ascii_uppercase())
}

fn capitalize_first(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut it = s.chars();
    if let Some(first) = it.next() {
        for uc in first.to_uppercase() {
            out.push(uc);
        }
    }
    out.extend(it);
    out
}

fn strip_outer_punct_bounds(text: &str, layout: Layout) -> (usize, usize) {
    let lead = match layout {
        Layout::Us => OUTER_LEAD_US,
        Layout::Il => OUTER_LEAD_IL,
    };
    let trail = match layout {
        Layout::Us => OUTER_TRAIL_US,
        Layout::Il => OUTER_TRAIL_IL,
    };
    let mut start = 0usize;
    for (idx, ch) in text.char_indices() {
        if lead.contains(ch) {
            start = idx + ch.len_utf8();
        } else {
            break;
        }
    }
    let mut end = text.len();
    for (idx, ch) in text.char_indices().rev() {
        if idx < start {
            break;
        }
        if trail.contains(ch) {
            end = idx;
        } else {
            break;
        }
    }
    (start, end)
}

fn strip_outer_punct(text: &str, layout: Layout) -> &str {
    let (s, e) = strip_outer_punct_bounds(text, layout);
    &text[s..e]
}

fn is_clean_script_token(core: &str, layout: Layout) -> bool {
    if core.is_empty() {
        return false;
    }
    match layout {
        Layout::Us => {
            if core.starts_with('\'') || core.starts_with('-') || core.ends_with('-') {
                return false;
            }
            core.chars()
                .all(|c| c.is_ascii_alphabetic() || c == '\'' || c == '-')
        }
        Layout::Il => {
            if core.starts_with('\'')
                || core.starts_with('"')
                || core.starts_with('-')
                || core.ends_with('-')
            {
                return false;
            }
            core.chars()
                .all(|c| is_he_letter(c) || c == '\'' || c == '"' || c == '-')
        }
    }
}

fn compound_zipf(det: &LanguageDetector, word: &str, layout: Layout) -> f32 {
    if layout != Layout::Us || !word.is_ascii() || word.len() < 6 {
        return 0.0;
    }
    let wf = det.wf(Layout::Us);
    let mut best = 0.0f32;
    for i in 3..word.len().saturating_sub(2) {
        let z1 = wf.raw_zipf(&word[..i]);
        if z1 < 3.8 {
            continue;
        }
        let z2 = wf.raw_zipf(&word[i..]);
        if z2 < 3.8 {
            continue;
        }
        let score = z1.min(z2) - 0.3;
        if score > best {
            best = score;
        }
    }
    for &suf in TECH_COMPOUND_SUFFIXES {
        if word.ends_with(suf) && word.len() >= suf.len() + 4 {
            let z1 = wf.raw_zipf(&word[..word.len() - suf.len()]);
            if z1 >= 3.8 {
                let score = z1 - 0.3;
                if score > best {
                    best = score;
                }
            }
        }
    }
    best
}

fn is_common_prefix(det: &LanguageDetector, layout: Layout, word: &str) -> bool {
    let wf = det.wf(layout);
    for (w, z) in &wf.words {
        if *z < 3.2 {
            break;
        }
        if w.len() > word.len() && w.starts_with(word) {
            return true;
        }
    }
    false
}

fn has_en_dl1_rival(det: &LanguageDetector, low: &str, min_zipf: f32) -> bool {
    if !low.is_ascii() {
        return false;
    }
    let wf = det.wf(Layout::Us);
    let bytes = low.as_bytes();
    let n = bytes.len();
    let mut buf = String::with_capacity(n + 1);

    // Deletions
    for i in 0..n {
        buf.clear();
        buf.push_str(&low[..i]);
        buf.push_str(&low[i + 1..]);
        if wf.zipf(&buf) >= min_zipf {
            return true;
        }
    }
    // Adjacent transpositions
    for i in 0..n.saturating_sub(1) {
        if bytes[i] != bytes[i + 1] {
            buf.clear();
            buf.push_str(&low[..i]);
            buf.push(bytes[i + 1] as char);
            buf.push(bytes[i] as char);
            buf.push_str(&low[i + 2..]);
            if wf.zipf(&buf) >= min_zipf {
                return true;
            }
        }
    }
    // Substitutions
    for i in 0..n {
        for ch in b'a'..=b'z' {
            if ch == bytes[i] {
                continue;
            }
            buf.clear();
            buf.push_str(&low[..i]);
            buf.push(ch as char);
            buf.push_str(&low[i + 1..]);
            if wf.zipf(&buf) >= min_zipf {
                return true;
            }
        }
    }
    // Insertions
    for i in 0..=n {
        for ch in b'a'..=b'z' {
            buf.clear();
            buf.push_str(&low[..i]);
            buf.push(ch as char);
            buf.push_str(&low[i..]);
            if wf.zipf(&buf) >= min_zipf {
                return true;
            }
        }
    }
    false
}

fn can_type_phrase(text: &str, layout: Layout) -> bool {
    for part in text.split(' ') {
        if part.is_empty() {
            continue;
        }
        if string_to_keystrokes(part, layout).is_none() {
            return false;
        }
    }
    true
}

fn ends_with_clause_punct(s: &str) -> bool {
    s.ends_with('.')
        || s.ends_with('!')
        || s.ends_with('?')
        || s.ends_with(';')
        || s.ends_with(':')
        || s.ends_with(',')
}

fn ends_with_sentence_punct(s: &str) -> bool {
    s.ends_with('.')
        || s.ends_with('!')
        || s.ends_with('?')
        || s.ends_with(';')
        || s.ends_with(':')
}

// ============================================================================
// ContextGRU-LM Resolver Methods (Ported from Python ContextTypoResolver)
// ============================================================================

#[derive(Debug, Clone)]
struct ContextSuggestion {
    target: String,
    ctx_lp: f32,
    ctx_gain: f32,
    margin: f32,
}

fn resolve_space_shift(
    det: &LanguageDetector,
    ctx_lm: &ContextGRULM,
    layout: Layout,
    prev_words: &[String],
    w1: &str,
    w2: &str,
) -> Option<(String, String, f32, f32, f32, f32)> {
    let wf = det.wf(layout);
    let lm = det.lm(layout);

    if layout == Layout::Il {
        let w1_chars: Vec<char> = w1.chars().collect();
        let w2_chars: Vec<char> = w2.chars().collect();
        if prev_words.is_empty() || w1_chars.len() != 1 || w2_chars.len() < 2 {
            return None;
        }
        if !w1_chars.iter().chain(w2_chars.iter()).all(|&c| is_he_letter(c)) {
            return None;
        }
        let last_prev = prev_words.last()?.as_str();
        let last_chars: Vec<char> = last_prev.chars().collect();
        if HE_LETTER_INDEX_PREV.contains(&last_prev) {
            return None;
        }
        if last_chars.len() >= 3 && matches!(last_chars[0], 'ב' | 'ה' | 'ל' | 'מ') {
            let rest: String = last_chars[1..].iter().collect();
            if HE_LETTER_INDEX_PREV.contains(&rest.as_str()) {
                return None;
            }
        }
        let a: String = [w1_chars[0], w2_chars[0]].iter().collect();
        let b: String = w2_chars[1..].iter().collect();
        let a_chars: Vec<char> = a.chars().collect();
        let b_chars: Vec<char> = b.chars().collect();
        if a_chars[..a_chars.len() - 1].iter().any(|&c| is_he_sofit(c))
            || b_chars[..b_chars.len() - 1].iter().any(|&c| is_he_sofit(c))
        {
            return None;
        }
        let za = wf.zipf(&a);
        let zb = wf.zipf(&b);
        if za.min(zb) < 6.0 {
            return None;
        }
        let lp_orig = ctx_lm.score_candidates(prev_words, &[w1.to_string()], &[w2.to_string()])[0];
        let lp_fix = ctx_lm.score_candidates(prev_words, &[a.clone()], &[b.clone()])[0];
        let gain = lp_fix - lp_orig;
        if lp_fix >= -9.0 && gain >= 12.0 {
            return Some((a, b, za, zb, lp_fix, gain));
        }
        return None;
    }

    // English
    if prev_words.is_empty() || w1.is_empty() || w2.is_empty() {
        return None;
    }
    let z1 = wf.zipf(w1);
    let z2 = wf.zipf(w2);
    let is_std_shift = z1.min(z2) <= 3.30 && z1.max(z2) >= 4.5;
    let is_wn_shift = z1.min(z2) <= 2.0 && z1.max(z2) >= 4.0;
    if !(is_std_shift || is_wn_shift) {
        return None;
    }

    let w1_chars: Vec<char> = w1.chars().collect();
    let w2_chars: Vec<char> = w2.chars().collect();
    let mut raw_pairs: Vec<(String, String)> = Vec::new();
    if w2_chars.len() >= 2 {
        let mut a = w1.to_string();
        a.push(w2_chars[0]);
        let b: String = w2_chars[1..].iter().collect();
        raw_pairs.push((a, b));
    }
    if w1_chars.len() >= 2 {
        let a: String = w1_chars[..w1_chars.len() - 1].iter().collect();
        let mut b = String::new();
        b.push(*w1_chars.last().unwrap());
        b.push_str(w2);
        raw_pairs.push((a, b));
    }

    let mut base_char_lm: Option<f32> = None;
    let mut cands: Vec<(String, String, f32, f32, bool, bool)> = Vec::new();
    for (a, b) in raw_pairs {
        if (a.len() == 1 && a != "a" && a != "i") || (b.len() == 1 && b != "a" && b != "i") {
            continue;
        }
        let za = wf.zipf(&a);
        let zb = wf.zipf(&b);
        let ok_std = is_std_shift && za.min(zb) >= 6.4 && ((za + zb) - (z1 + z2)) >= 3.5;
        let mut ok_wn = false;
        if is_wn_shift && za.min(zb) >= 5.8 && ((za + zb) - (z1 + z2)) >= 5.0 {
            let base = *base_char_lm.get_or_insert_with(|| lm.mean_log_prob(w1) + lm.mean_log_prob(w2));
            let dlm = (lm.mean_log_prob(&a) + lm.mean_log_prob(&b)) - base;
            ok_wn = dlm >= 1.2;
        }
        if ok_std || ok_wn {
            cands.push((a, b, za, zb, ok_std, ok_wn));
        }
    }
    if cands.is_empty() {
        return None;
    }

    let lp_orig = ctx_lm.score_candidates(prev_words, &[w1.to_string()], &[w2.to_string()])[0];
    let mut best: Option<(String, String, f32, f32, f32, f32)> = None;
    for (a, b, za, zb, ok_std, ok_wn) in cands {
        let lp_fix = ctx_lm.score_candidates(prev_words, &[a.clone()], &[b.clone()])[0];
        let gain = lp_fix - lp_orig;
        if (ok_std && lp_fix >= -8.5 && gain >= 9.0) || (ok_wn && lp_fix >= -12.0 && gain >= 14.0) {
            if best.as_ref().map_or(true, |b_cur| gain > b_cur.5) {
                best = Some((a, b, za, zb, lp_fix, gain));
            }
        }
    }
    best
}

fn resolve_oov(
    det: &LanguageDetector,
    ctx_lm: &ContextGRULM,
    layout: Layout,
    prev_words: &[String],
    typed: &str,
    is_proper_prefix: bool,
    other_layout_zipf: f32,
) -> Option<ContextSuggestion> {
    let t_chars: Vec<char> = typed.chars().collect();
    let t_len = t_chars.len();
    if prev_words.is_empty() || t_len < 4 || is_proper_prefix || other_layout_zipf >= 2.5 {
        return None;
    }

    let wf = det.wf(layout);
    let lm = det.lm(layout);
    let engine = det.typo_engine(layout);
    let cur_z = wf.zipf(typed);

    let is_he_webnoise = layout == Layout::Il
        && cur_z > 0.0
        && cur_z <= 1.65
        && t_chars.iter().all(|&c| is_he_letter(c));

    let is_he_nonfinal_sofit = layout == Layout::Il
        && cur_z <= 1.65
        && t_chars.iter().all(|&c| is_he_letter(c))
        && t_chars[..t_len - 1].iter().any(|&c| is_he_sofit(c))
        && !(0..t_len - 1).any(|i| is_he_sofit(t_chars[i]) && t_chars[i] == t_chars[i + 1])
        && !(1..t_len - 1).any(|i| {
            if !is_he_sofit(t_chars[i]) || t_len - (i + 1) < 2 {
                return false;
            }
            let left: String = t_chars[..=i].iter().collect();
            let right: String = t_chars[i + 1..].iter().collect();
            wf.zipf(&left) >= 3.5 && wf.zipf(&right) >= 3.5
        });

    if t_len == 4 && !((layout == Layout::Us && cur_z == 0.0) || is_he_webnoise || is_he_nonfinal_sofit) {
        return None;
    }

    let is_en_wn_swap56 = layout == Layout::Us
        && (5..=6).contains(&t_len)
        && cur_z > 0.0
        && cur_z <= 1.65
        && typed.is_ascii()
        && typed.chars().all(|c| c.is_ascii_lowercase());

    if cur_z > 0.0 {
        if layout == Layout::Us {
            if !is_en_wn_swap56 && (t_len < 7 || cur_z > 1.9) {
                return None;
            }
        } else if !(is_he_webnoise || is_he_nonfinal_sofit) {
            return None;
        }
    }

    let w2z = &engine.index.word_to_zipf;
    let (split_z, split_a, split_b) = best_missing_space_split(typed, w2z);
    if split_z >= 3.3 && !(layout == Layout::Us && (split_z < 5.0 || is_en_wn_swap56)) {
        return None;
    }
    let has_spurious_split = layout == Layout::Us && split_z >= 3.3;

    let is_en_lead_mash_pair = if layout == Layout::Us && cur_z == 0.0 && t_len >= 5 && t_chars[0] != t_chars[1] {
        let c0: String = t_chars[1..].iter().collect();
        let mut c1 = String::with_capacity(typed.len());
        c1.push(t_chars[0]);
        for &ch in &t_chars[2..] {
            c1.push(ch);
        }
        key_distance(t_chars[0], t_chars[1], Layout::Us) <= 1.45
            && w2z.get(&c0).copied().unwrap_or(0.0) >= 4.0
            && w2z.get(&c1).copied().unwrap_or(0.0) >= 4.0
    } else {
        false
    };

    if !is_en_wn_swap56 && is_valid_morph_form(typed, layout, w2z, is_en_lead_mash_pair) {
        return None;
    }

    let mut ranked = engine.retrieve_and_align(typed, 14);
    ranked.truncate(6);
    if t_len == 4 {
        ranked.retain(|(w, _, al)| {
            al.dl_ops == 1 || (layout == Layout::Us && al.rot3_cnt == 1 && w.chars().count() == 4)
        });
    }
    if ranked.is_empty() {
        return None;
    }

    let mut cand_words = Vec::with_capacity(ranked.len() + 1);
    cand_words.push(typed.to_string());
    for (w, _, _) in &ranked {
        cand_words.push(w.clone());
    }
    let lps = ctx_lm.score_candidates(prev_words, &cand_words, &[]);
    let lp_typ = lps[0];
    let mut scored: Vec<(f32, f32, f32, String, f32, crate::keyboard_align::AlignResult)> = ranked
        .into_iter()
        .zip(lps.into_iter().skip(1))
        .map(|((w, z, al), lp)| {
            let nc = lp + 1.15 * z - 6.5 * al.cost;
            (nc, lp, lp - lp_typ, w, z, al)
        })
        .collect();
    scored.sort_by(|a, b| b.0.total_cmp(&a.0));

    let (nc1, lp1, gain1, ref w1, z1, al1) = scored[0];
    let w1_chars: Vec<char> = w1.chars().collect();
    let w1_len = w1_chars.len();
    let top2_nc = if scored.len() > 1 { scored[1].0 } else { -99.0 };
    let margin = nc1 - top2_nc;
    let nc_gain = nc1 - lp_typ;

    // Protect lowercase missed-space merges of 'i' + attested English word
    if layout == Layout::Us
        && cur_z == 0.0
        && al1.dl_ops >= 2
        && t_len >= 6
        && t_chars[0] == 'i'
        && typed.is_ascii()
        && typed.chars().all(|c| c.is_ascii_lowercase())
        && wf.zipf(&typed[1..]) >= 3.5
    {
        return None;
    }

    let is_pure_dbl_rep = al1.dl_ops == 1
        && t_len == w1_len + 1
        && (0..t_len - 1).any(|i| {
            if t_chars[i] != t_chars[i + 1] {
                return false;
            }
            let mut s = String::with_capacity(typed.len());
            for &ch in &t_chars[..i] {
                s.push(ch);
            }
            for &ch in &t_chars[i + 1..] {
                s.push(ch);
            }
            s == *w1
        });

    if has_spurious_split {
        if is_en_wn_swap56 {
            if al1.dl_ops == 1
                && (al1.swap_xhand + al1.swap_shand) == 1
                && z1 >= 5.5
                && (z1 - cur_z) >= 4.0
                && lp1 >= -7.0
                && gain1 >= 7.0
                && nc_gain >= 10.0
                && margin >= 8.0
            {
                let lp_split_wn = ctx_lm.score_candidates(prev_words, &[split_a], &[split_b])[0];
                if (lp1 - lp_split_wn) >= 3.5 {
                    let dlm = lm.mean_log_prob(w1) - lm.mean_log_prob(typed);
                    if dlm >= 0.60 {
                        return Some(ContextSuggestion {
                            target: w1.clone(),
                            ctx_lp: lp1,
                            ctx_gain: gain1,
                            margin,
                        });
                    }
                }
            }
            return None;
        }
        let is_pure_omit = split_z < 4.6 && al1.dl_ops == 1 && al1.del_cnt == 1;
        let is_pure_dbl = split_z < 4.6 && is_pure_dbl_rep;
        let is_pure_swap = t_len >= 6
            && split_z < 4.6
            && al1.dl_ops == 1
            && (al1.swap_xhand + al1.swap_shand) == 1;
        let is_pure_omit2 = t_len >= 7 && al1.dl_ops == 2 && al1.del_cnt == 2;
        if !(is_pure_omit || is_pure_dbl || is_pure_swap || is_pure_omit2) {
            return None;
        }
        let lp_split = ctx_lm.score_candidates(prev_words, &[split_a], &[split_b])[0];
        let min_split_gap = if is_pure_dbl {
            5.0
        } else if is_pure_omit && t_len == 4 && split_z < 4.2 {
            4.5
        } else if is_pure_omit2 {
            8.5
        } else {
            10.0
        };
        if (lp1 - lp_split) < min_split_gap {
            return None;
        }
        if is_pure_swap && (lp1 < -15.0 || gain1 < 5.0 || nc_gain < 5.0 || margin < 4.0) {
            return None;
        }
        if is_pure_omit2 && (lp1 < -10.0 || gain1 < 12.0 || nc_gain < 10.0 || margin < 7.0) {
            return None;
        }
    }

    // Dual-word leading mash pair
    if is_en_lead_mash_pair {
        let c0_lm: String = t_chars[1..].iter().collect();
        let mut c1_lm = String::with_capacity(typed.len());
        c1_lm.push(t_chars[0]);
        for &ch in &t_chars[2..] {
            c1_lm.push(ch);
        }
        if (*w1 == c0_lm || *w1 == c1_lm) && al1.dl_ops == 1 {
            let rival_lm = if *w1 == c0_lm { c1_lm } else { c0_lm };
            let rival_lp = scored
                .iter()
                .find(|x| x.3 == rival_lm)
                .map(|x| x.1)
                .unwrap_or_else(|| ctx_lm.score_candidates(prev_words, &[rival_lm], &[])[0]);
            if lp1 >= -7.8
                && gain1 >= 11.5
                && nc_gain >= 11.5
                && (lp1 - rival_lp) >= 3.5
                && margin >= 3.5
            {
                return Some(ContextSuggestion {
                    target: w1.clone(),
                    ctx_lp: lp1,
                    ctx_gain: gain1,
                    margin,
                });
            }
        }
        return None;
    }

    // Leading anticipatory-echo insertion (EN)
    if layout == Layout::Us
        && cur_z == 0.0
        && t_len >= 4
        && w1_len >= 3
        && t_len == w1_len + 1
        && t_chars[1..] == w1_chars[..]
        && w1_chars[1..].contains(&t_chars[0])
        && al1.dl_ops == 1
        && z1 >= 5.75
    {
        let cur_lm = lm.mean_log_prob(typed);
        let dlm = lm.mean_log_prob(w1) - cur_lm;
        if cur_lm <= -2.75
            && dlm >= 0.60
            && lp1 >= -9.5
            && gain1 >= 7.0
            && nc_gain >= 7.0
            && margin >= 6.0
        {
            return Some(ContextSuggestion {
                target: w1.clone(),
                ctx_lp: lp1,
                ctx_gain: gain1,
                margin,
            });
        }
    }

    // 4-char EN severely un-English single adjacent swap
    if layout == Layout::Us
        && cur_z == 0.0
        && t_len == 4
        && w1_len == 4
        && al1.dl_ops == 1
        && (al1.swap_xhand + al1.swap_shand) == 1
        && z1 >= 2.8
        && lp1 >= -9.8
        && gain1 >= 10.5
        && nc_gain >= 11.0
        && margin >= 4.5
    {
        let cur_lm4 = lm.mean_log_prob(typed);
        let dlm4 = lm.mean_log_prob(w1) - cur_lm4;
        if cur_lm4 <= -3.70 && dlm4 >= 1.20 {
            let mut swaps1: FxHashSet<String> = FxHashSet::default();
            for ia in 0..3 {
                if t_chars[ia] != t_chars[ia + 1] {
                    let mut c = t_chars.clone();
                    c.swap(ia, ia + 1);
                    swaps1.insert(c.into_iter().collect());
                }
            }
            let mut tau2_best_z = 0.0f32;
            for s1 in &swaps1 {
                let s1c: Vec<char> = s1.chars().collect();
                for ja in 0..3 {
                    if s1c[ja] == s1c[ja + 1] {
                        continue;
                    }
                    let mut c = s1c.clone();
                    c.swap(ja, ja + 1);
                    let cand2: String = c.into_iter().collect();
                    if cand2 == typed || swaps1.contains(&cand2) {
                        continue;
                    }
                    let z2 = wf.zipf(&cand2);
                    if z2 > tau2_best_z {
                        tau2_best_z = z2;
                    }
                }
            }
            if !((tau2_best_z >= 5.0 && tau2_best_z >= z1 - 1.0) || tau2_best_z >= z1) {
                return Some(ContextSuggestion {
                    target: w1.clone(),
                    ctx_lp: lp1,
                    ctx_gain: gain1,
                    margin,
                });
            }
        }
    }

    // 4-char EN exact-anagram 3-char cyclic rollover
    if layout == Layout::Us
        && cur_z == 0.0
        && t_len == 4
        && w1_len == 4
        && al1.rot3_cnt == 1
        && z1 >= 6.0
        && lp1 >= -6.5
        && gain1 >= 12.0
        && nc_gain >= 14.0
        && margin >= 3.0
    {
        let mut s_t = t_chars.clone();
        let mut s_w = w1_chars.clone();
        s_t.sort_unstable();
        s_w.sort_unstable();
        if s_t == s_w {
            let cur_lm4r = lm.mean_log_prob(typed);
            let dlm4r = lm.mean_log_prob(w1) - cur_lm4r;
            if cur_lm4r <= -3.40 && dlm4r >= 1.20 {
                return Some(ContextSuggestion {
                    target: w1.clone(),
                    ctx_lp: lp1,
                    ctx_gain: gain1,
                    margin,
                });
            }
        }
    }

    // 4-char EN OOV internal single-letter omission into 5-char word when context confirms it
    // (e.g. `how can we slve?` -> `how can we solve?`, disambiguating `solve` vs `slave`).
    if layout == Layout::Us
        && cur_z == 0.0
        && t_len == 4
        && w1_len == 5
        && al1.dl_ops == 1
        && al1.del_cnt == 1
        && t_chars[0] == w1_chars[0]
        && t_chars[3] == w1_chars[4]
        && z1 >= 4.2
        && lp1 >= -13.0
        && gain1 >= 4.2
        && margin >= 2.5
    {
        let dlm4o = lm.mean_log_prob(w1) - lm.mean_log_prob(typed);
        if dlm4o >= 0.75 {
            return Some(ContextSuggestion {
                target: w1.clone(),
                ctx_lp: lp1,
                ctx_gain: gain1,
                margin,
            });
        }
    }

    // Guards
    if (t_len < 5 && !(is_he_webnoise || is_he_nonfinal_sofit)) || w1_len < 4 {
        return None;
    }
    if layout == Layout::Us && typed.ends_with('s') && &typed[..typed.len() - 1] == w1.as_str() {
        return None;
    }
    if layout == Layout::Us
        && t_len == w1_len + 1
        && t_chars[1..] == w1_chars[..]
        && key_distance(t_chars[0], w1_chars[0], layout) > 1.45
    {
        return None;
    }
    if t_len == 5 && al1.dl_ops > 1 {
        return None;
    }

    // 5-6 char EN pure doubled-letter repeat
    if layout == Layout::Us
        && cur_z == 0.0
        && (5..=6).contains(&t_len)
        && is_pure_dbl_rep
        && z1 >= 5.0
        && lp1 >= -8.0
        && gain1 >= 10.0
        && nc_gain >= 10.0
        && margin >= 5.0
    {
        let dlm_dbl = lm.mean_log_prob(w1) - lm.mean_log_prob(typed);
        if dlm_dbl >= 0.15 {
            return Some(ContextSuggestion {
                target: w1.clone(),
                ctx_lp: lp1,
                ctx_gain: gain1,
                margin,
            });
        }
    }

    // 5-6 char EN web-noise single adjacent swap
    if is_en_wn_swap56 {
        if al1.dl_ops == 1
            && (al1.swap_xhand + al1.swap_shand) == 1
            && z1 >= 5.0
            && (z1 - cur_z) >= 3.5
            && lp1 >= -7.0
            && gain1 >= 10.0
            && nc_gain >= 10.0
            && margin >= 6.0
        {
            let dlm_wn56 = lm.mean_log_prob(w1) - lm.mean_log_prob(typed);
            if dlm_wn56 >= 0.45 {
                return Some(ContextSuggestion {
                    target: w1.clone(),
                    ctx_lp: lp1,
                    ctx_gain: gain1,
                    margin,
                });
            }
        }
        return None;
    }

    // Protect natural-sounding rare EN words (len <= 6)
    if layout == Layout::Us && t_len <= 6 {
        let cur_lm_en = lm.mean_log_prob(typed);
        if cur_lm_en > -2.55 {
            if t_len == 6
                && cur_z == 0.0
                && al1.dl_ops == 1
                && (al1.swap_xhand + al1.swap_shand) == 1
                && cur_lm_en <= -2.30
                && (lm.mean_log_prob(w1) - cur_lm_en) >= 0.30
                && z1 >= 4.5
                && lp1 >= -10.0
                && gain1 >= 8.0
                && nc_gain >= 8.0
                && margin >= 6.0
            {
                return Some(ContextSuggestion {
                    target: w1.clone(),
                    ctx_lp: lp1,
                    ctx_gain: gain1,
                    margin,
                });
            }
            return None;
        }
    }

    // Hebrew gates
    if layout == Layout::Il {
        if is_he_nonfinal_sofit
            && !w1_chars[..w1_len - 1].iter().any(|&c| is_he_sofit(c))
            && al1.dl_ops == 1
            && (al1.sub_adj + al1.sofit_cnt) == 1
            && al1.cost <= 0.60
            && z1 >= 4.5
            && (z1 - cur_z) >= 3.0
            && lp1 >= -10.0
            && gain1 >= 5.2
            && nc_gain >= 6.0
            && margin >= 5.0
            && other_layout_zipf < 2.0
        {
            let dlm_he_sf = lm.mean_log_prob(w1) - lm.mean_log_prob(typed);
            if dlm_he_sf >= 0.80 {
                return Some(ContextSuggestion {
                    target: w1.clone(),
                    ctx_lp: lp1,
                    ctx_gain: gain1,
                    margin,
                });
            }
        }
        if cur_z > 0.0 {
            if is_he_webnoise
                && al1.dl_ops == 1
                && (al1.swap_xhand + al1.swap_shand) == 1
                && z1 >= 5.3
                && (z1 - cur_z) >= 4.0
                && lp1 >= -10.0
                && gain1 >= 5.2
                && nc_gain >= 6.0
                && margin >= 5.0
            {
                let mut gershayim = String::with_capacity(typed.len() + 1);
                for &ch in &t_chars[..t_len - 1] {
                    gershayim.push(ch);
                }
                gershayim.push('"');
                gershayim.push(t_chars[t_len - 1]);
                let mut is_acronym = wf.zipf(&gershayim) >= 2.35;
                if !is_acronym && matches!(t_chars[0], 'ו' | 'ה' | 'ב' | 'ל' | 'כ' | 'מ' | 'ש') && t_len >= 4 {
                    let mut g2 = String::with_capacity(typed.len() + 1);
                    for &ch in &t_chars[1..t_len - 1] {
                        g2.push(ch);
                    }
                    g2.push('"');
                    g2.push(t_chars[t_len - 1]);
                    if wf.zipf(&g2) >= 2.6 {
                        is_acronym = true;
                    }
                }
                if !is_acronym && (lm.mean_log_prob(w1) - lm.mean_log_prob(typed)) >= 0.25 {
                    return Some(ContextSuggestion {
                        target: w1.clone(),
                        ctx_lp: lp1,
                        ctx_gain: gain1,
                        margin,
                    });
                }
            }
            return None;
        }
        if al1.dl_ops <= 1 && al1.cost <= 0.70 && al1.sub_far == 0 && al1.ins_far == 0 {
            if z1 >= 3.8 && lp1 >= -15.5 && gain1 >= 3.5 && nc_gain >= 3.5 && margin >= 3.5 {
                return Some(ContextSuggestion {
                    target: w1.clone(),
                    ctx_lp: lp1,
                    ctx_gain: gain1,
                    margin,
                });
            }
        }
        if t_len >= 6
            && al1.dl_ops == 2
            && al1.cost <= 1.05
            && al1.sub_far == 0
            && al1.ins_far == 0
            && (al1.swap_xhand + al1.swap_shand) >= 1
            && al1.del_cnt == 0
            && z1 >= 5.2
            && lp1 >= -12.5
            && gain1 >= 12.0
            && nc_gain >= 12.0
            && margin >= 6.0
            && lm.mean_log_prob(typed) <= -3.30
        {
            return Some(ContextSuggestion {
                target: w1.clone(),
                ctx_lp: lp1,
                ctx_gain: gain1,
                margin,
            });
        }
        return None;
    }

    // EN web-noise gate (0 < cur_z <= 1.9, len >= 7)
    if cur_z > 0.0 {
        let is_wn_omit = al1.dl_ops == 1 && al1.del_cnt == 1 && t_len >= 8;
        let is_wn_omit7 = al1.dl_ops == 1 && al1.del_cnt == 1 && t_len == 7 && cur_z <= 1.5;
        let is_wn_swap = al1.dl_ops == 1 && (al1.swap_xhand + al1.swap_shand) == 1 && t_len >= 7;
        if !(is_wn_omit || is_wn_omit7 || is_wn_swap) {
            return None;
        }
        let dlm_wn = lm.mean_log_prob(w1) - lm.mean_log_prob(typed);
        if is_wn_omit7 {
            if z1 < 4.5
                || (z1 - cur_z) < 3.3
                || lp1 < -12.0
                || gain1 < 10.0
                || nc_gain < 10.0
                || margin < 6.0
                || dlm_wn < 0.35
            {
                return None;
            }
            return Some(ContextSuggestion {
                target: w1.clone(),
                ctx_lp: lp1,
                ctx_gain: gain1,
                margin,
            });
        }
        if z1 < 4.2 || (z1 - cur_z) < 2.8 || lp1 < -15.0 || gain1 < 5.0 || nc_gain < 5.0 || margin < 5.0 {
            return None;
        }
        if dlm_wn < 0.25 {
            if is_wn_swap
                && z1 >= 4.4
                && (z1 - cur_z) >= 3.0
                && lp1 >= -12.0
                && gain1 >= 9.0
                && nc_gain >= 9.0
                && margin >= 7.0
                && !(typed.ends_with("ise") && w1.ends_with("ies"))
            {
                return Some(ContextSuggestion {
                    target: w1.clone(),
                    ctx_lp: lp1,
                    ctx_gain: gain1,
                    margin,
                });
            }
            return None;
        }
        return Some(ContextSuggestion {
            target: w1.clone(),
            ctx_lp: lp1,
            ctx_gain: gain1,
            margin,
        });
    }

    // 6->7 strictly-OOV EN single swap + omission
    if t_len == 6
        && w1_len == 7
        && al1.dl_ops == 2
        && al1.del_cnt == 1
        && (al1.swap_xhand + al1.swap_shand) == 1
        && al1.cost <= 1.35
        && z1 >= 4.5
        && lp1 >= -10.5
        && gain1 >= 10.0
        && nc_gain >= 10.0
        && margin >= 3.0
    {
        let cur_lm6 = lm.mean_log_prob(typed);
        if cur_lm6 <= -2.70 && (lm.mean_log_prob(w1) - cur_lm6) >= 1.0 {
            return Some(ContextSuggestion {
                target: w1.clone(),
                ctx_lp: lp1,
                ctx_gain: gain1,
                margin,
            });
        }
    }

    // Multi-edit guard (dl_ops >= 3)
    if al1.dl_ops >= 3 {
        if t_len < 8 || w1_len < 6 || (al1.cost > 1.70 && t_len < 9) || gain1 < 8.0 {
            return None;
        }
        let cur_lm3 = lm.mean_log_prob(typed);
        let dlm3 = lm.mean_log_prob(w1) - cur_lm3;
        let min_dlm3 = if t_len >= 11 && cur_lm3 <= -2.85 && lp1 >= -15.0 && gain1 >= 25.0 && margin >= 8.0 {
            0.65
        } else {
            0.80
        };
        if dlm3 < min_dlm3 {
            return None;
        }
        if cur_lm3 > -2.85 && !(t_len >= 9 && dlm3 >= 1.20 && gain1 >= 15.0) {
            return None;
        }
    }

    let max_cost = if t_len <= 6 {
        0.95
    } else if t_len <= 9 {
        1.85
    } else {
        2.25
    };
    let min_lp = if t_len <= 9 { -18.0 } else { -21.5 };
    if al1.cost > max_cost || z1 < 3.3 || lp1 < min_lp {
        return None;
    }
    if t_len <= 8 && (al1.sub_far > 0 || al1.ins_far > 0) {
        return None;
    }
    if gain1 >= 1.9 && nc_gain >= 1.5 && margin >= 2.4 {
        return Some(ContextSuggestion {
            target: w1.clone(),
            ctx_lp: lp1,
            ctx_gain: gain1,
            margin,
        });
    }
    None
}

fn resolve_short_graze_lookahead(
    det: &LanguageDetector,
    ctx_lm: &ContextGRULM,
    prev_words: &[String],
    typed: &str,
    next_word: &str,
) -> Option<ContextSuggestion> {
    if next_word.is_empty() || typed.len() != 2 || !typed.is_ascii() {
        return None;
    }
    let b = typed.as_bytes();
    let target_ch = b[0] as char;
    if (target_ch != 'i' && target_ch != 'a') || b[1] == b[0] {
        return None;
    }
    let wf = det.wf(Layout::Us);
    let zw = wf.zipf(typed);
    if zw >= 4.5 {
        return None;
    }
    let target = target_ch.to_string();
    let al = keyboard_align(typed, &target, Layout::Us);
    if !(al.dl_ops == 1 && al.ins_adj == 1 && al.cost <= 0.60) {
        return None;
    }

    let w2z = &det.typo_engine(Layout::Us).index.word_to_zipf;
    let mut rival_scores: FxHashMap<String, f32> = FxHashMap::default();
    let c1_str = (b[1] as char).to_string();
    rival_scores.insert(c1_str.clone(), wf.zipf(&c1_str));
    let sw = format!("{}{}", b[1] as char, b[0] as char);
    if sw != typed {
        let zsw = w2z.get(&sw).copied().unwrap_or(0.0);
        if zsw >= 4.0 {
            rival_scores.insert(sw, zsw);
        }
    }
    for ch in 'a'..='z' {
        let cands = [
            format!("{ch}{}", b[1] as char),
            format!("{}{ch}", b[0] as char),
            format!("{ch}{typed}"),
            format!("{}{ch}{}", b[0] as char, b[1] as char),
            format!("{typed}{ch}"),
        ];
        for cand in cands {
            if cand != typed && cand != target {
                let zc = w2z.get(&cand).copied().unwrap_or(0.0);
                if zc >= 4.0 {
                    rival_scores.insert(cand, zc);
                }
            }
        }
    }
    let mut rivals: Vec<(String, f32)> = rival_scores.into_iter().collect();
    rivals.sort_by(|a, b| b.1.total_cmp(&a.1));
    rivals.truncate(10);

    let mut cand_list = Vec::with_capacity(2 + rivals.len());
    cand_list.push(typed.to_string());
    cand_list.push(target.clone());
    for (w, _) in rivals {
        cand_list.push(w);
    }

    let lps_both = ctx_lm.score_candidates(prev_words, &cand_list, &[next_word.to_string()]);
    let lp_orig_both = lps_both[0];
    let lp_best_both = lps_both[1];
    let best_rival_both = lps_both[2..]
        .iter()
        .copied()
        .fold(f32::NEG_INFINITY, f32::max);
    let best_rival_both = if best_rival_both.is_finite() {
        best_rival_both
    } else {
        -99.0
    };
    let margin = lp_best_both - best_rival_both;
    let gain = lp_best_both - lp_orig_both;
    if lp_best_both < -5.0 || gain < 18.5 || margin < 3.5 {
        return None;
    }

    let lps_left = ctx_lm.score_candidates(prev_words, &[typed.to_string(), target.clone()], &[]);
    let left_gain = lps_left[1] - lps_left[0];
    let right_gain = (lp_best_both - lps_left[1]) - (lp_orig_both - lps_left[0]);
    if left_gain < 9.0 || right_gain < 7.1 {
        return None;
    }

    Some(ContextSuggestion {
        target,
        ctx_lp: lp_best_both,
        ctx_gain: gain,
        margin,
    })
}

fn resolve_double_letter_omit_with_right_context(
    det: &LanguageDetector,
    ctx_lm: &ContextGRULM,
    prev_words: &[String],
    typed: &str,
    next_word: &str,
) -> Option<ContextSuggestion> {
    if next_word.is_empty()
        || typed.len() != 4
        || !typed.is_ascii()
        || !typed.chars().all(|c| c.is_ascii_lowercase())
    {
        return None;
    }
    let wf = det.wf(Layout::Us);
    let zw = wf.zipf(typed);
    if !(zw > 0.0 && zw <= 2.2) {
        return None;
    }

    let mut target_map: FxHashMap<String, f32> = FxHashMap::default();
    for i in [1usize, 2usize] {
        let cw = format!("{}{}{}", &typed[..i], &typed[i..=i], &typed[i..]);
        let zc = wf.zipf(&cw);
        if zc >= 5.0 && (zc - zw) >= 2.8 {
            target_map.insert(cw, zc);
        }
    }
    if target_map.is_empty() {
        return None;
    }

    let mut rival_set: FxHashSet<String> = target_map.keys().cloned().collect();
    for (cw, zc) in det.typo_engine(Layout::Us).index.retrieve(typed, 24) {
        if cw != typed && zc >= 3.5 && keyboard_align(typed, &cw, Layout::Us).dl_ops <= 1 {
            rival_set.insert(cw);
        }
    }
    let mut cand_list: Vec<String> = rival_set.into_iter().collect();
    cand_list.sort();

    let mut cand_words = Vec::with_capacity(cand_list.len() + 1);
    cand_words.push(typed.to_string());
    cand_words.extend(cand_list.iter().cloned());
    let lps_both = ctx_lm.score_candidates(prev_words, &cand_words, &[next_word.to_string()]);
    let lp_typed_both = lps_both[0];

    let mut scored: Vec<(f32, &str)> = cand_list
        .iter()
        .zip(lps_both.iter().skip(1))
        .map(|(w, &lp)| (lp, w.as_str()))
        .collect();
    scored.sort_by(|a, b| b.0.total_cmp(&a.0));

    let (best_lp, best_w) = scored[0];
    let &_best_z = target_map.get(best_w)?;
    let sec_lp = if scored.len() > 1 { scored[1].0 } else { -99.0 };
    let margin = best_lp - sec_lp;
    let best_gain = best_lp - lp_typed_both;

    let lps_left = ctx_lm.score_candidates(prev_words, &[typed.to_string(), best_w.to_string()], &[]);
    let left_gain = lps_left[1] - lps_left[0];
    let right_gain = (best_lp - lps_left[1]) - (lp_typed_both - lps_left[0]);

    if best_lp >= -12.0
        && best_gain >= 8.0
        && margin >= 3.5
        && left_gain >= 4.5
        && right_gain >= 2.5
    {
        return Some(ContextSuggestion {
            target: best_w.to_string(),
            ctx_lp: best_lp,
            ctx_gain: best_gain,
            margin,
        });
    }
    None
}

fn resolve_short_swap_with_right_context(
    det: &LanguageDetector,
    ctx_lm: &ContextGRULM,
    prev_words: &[String],
    typed: &str,
    next_word: &str,
) -> Option<ContextSuggestion> {
    if next_word.is_empty()
        || typed.len() != 3
        || !typed.is_ascii()
        || !typed.chars().all(|c| c.is_ascii_lowercase())
    {
        return None;
    }
    let wf = det.wf(Layout::Us);
    let lm = det.lm(Layout::Us);
    let zw = wf.zipf(typed);
    if !(zw > 0.0 && zw <= 2.95) {
        return None;
    }

    let bytes = typed.as_bytes();
    let mut swap_targets: Vec<(String, f32)> = Vec::new();
    let mut seen_sw: FxHashSet<String> = FxHashSet::default();
    for i in [0usize, 1usize] {
        if bytes[i] == bytes[i + 1] {
            continue;
        }
        let mut b = [bytes[0], bytes[1], bytes[2]];
        b.swap(i, i + 1);
        let cw = std::str::from_utf8(&b).ok()?.to_string();
        if !seen_sw.insert(cw.clone()) {
            continue;
        }
        let zc = wf.zipf(&cw);
        if zc >= 5.80 && (zc - zw) >= 3.00 {
            swap_targets.push((cw, zc));
        }
    }
    if swap_targets.is_empty() {
        return None;
    }

    let cur_lm = lm.mean_log_prob(typed);
    if cur_lm > -2.80 {
        return None;
    }
    let mut target_map: FxHashMap<String, f32> = FxHashMap::default();
    for (cw, zc) in swap_targets {
        if (lm.mean_log_prob(&cw) - cur_lm) >= 0.70 {
            target_map.insert(cw, zc);
        }
    }
    if target_map.is_empty() {
        return None;
    }

    let mut rival_set: FxHashSet<String> = target_map.keys().cloned().collect();
    let w2z = &det.typo_engine(Layout::Us).index.word_to_zipf;
    for i in 0..3 {
        let c2 = format!("{}{}", &typed[..i], &typed[i + 1..]);
        if w2z.get(&c2).copied().unwrap_or(0.0) >= 3.5 || wf.zipf(&c2) >= 3.5 {
            rival_set.insert(c2);
        }
        for ch in 'a'..='z' {
            if ch as u8 != bytes[i] {
                let csub = format!("{}{ch}{}", &typed[..i], &typed[i + 1..]);
                if w2z.get(&csub).copied().unwrap_or(0.0) >= 3.5 {
                    rival_set.insert(csub);
                }
            }
        }
    }
    for i in [0usize, 1usize] {
        if bytes[i] != bytes[i + 1] {
            let mut b = [bytes[0], bytes[1], bytes[2]];
            b.swap(i, i + 1);
            if let Ok(csw) = std::str::from_utf8(&b) {
                if w2z.get(csw).copied().unwrap_or(0.0) >= 3.5 {
                    rival_set.insert(csw.to_string());
                }
            }
        }
    }
    for (cw, zc) in det.typo_engine(Layout::Us).index.retrieve(typed, 24) {
        if cw != typed && cw.len() == 4 && zc >= 3.5 && keyboard_align(typed, &cw, Layout::Us).dl_ops <= 1 {
            rival_set.insert(cw);
        }
    }

    let mut cand_list: Vec<String> = rival_set.into_iter().collect();
    cand_list.sort();
    let mut cand_words = Vec::with_capacity(cand_list.len() + 1);
    cand_words.push(typed.to_string());
    cand_words.extend(cand_list.iter().cloned());

    let lps_both = ctx_lm.score_candidates(prev_words, &cand_words, &[next_word.to_string()]);
    let lp_typed_both = lps_both[0];
    let mut scored: Vec<(f32, &str)> = cand_list
        .iter()
        .zip(lps_both.iter().skip(1))
        .map(|(w, &lp)| (lp, w.as_str()))
        .collect();
    scored.sort_by(|a, b| b.0.total_cmp(&a.0));

    let (best_lp, best_w) = scored[0];
    let &_best_z = target_map.get(best_w)?;
    let sec_lp = if scored.len() > 1 { scored[1].0 } else { -99.0 };
    let margin = best_lp - sec_lp;
    let best_gain = best_lp - lp_typed_both;

    let lps_left = ctx_lm.score_candidates(prev_words, &[typed.to_string(), best_w.to_string()], &[]);
    let lp_left_best = lps_left[1];
    let left_gain = lp_left_best - lps_left[0];
    let right_gain = (best_lp - lp_left_best) - (lp_typed_both - lps_left[0]);

    let ok = if prev_words.is_empty() {
        best_lp >= -12.0
            && lp_left_best >= -5.5
            && best_gain >= 15.0
            && left_gain >= 10.5
            && right_gain >= 3.5
            && margin >= 3.5
    } else {
        best_lp >= -12.5
            && lp_left_best >= -5.8
            && best_gain >= 14.5
            && left_gain >= 10.5
            && right_gain >= 2.2
            && margin >= 3.5
    };
    if !ok {
        return None;
    }

    Some(ContextSuggestion {
        target: best_w.to_string(),
        ctx_lp: best_lp,
        ctx_gain: best_gain,
        margin,
    })
}

fn resolve_short_swap2_with_right_context(
    det: &LanguageDetector,
    ctx_lm: &ContextGRULM,
    prev_words: &[String],
    typed: &str,
    next_word: &str,
) -> Option<ContextSuggestion> {
    if next_word.is_empty()
        || typed.len() != 2
        || !typed.is_ascii()
        || !typed.chars().all(|c| c.is_ascii_lowercase())
    {
        return None;
    }
    let wf = det.wf(Layout::Us);
    let b = typed.as_bytes();
    let tgt = format!("{}{}", b[1] as char, b[0] as char);
    if tgt == typed || !EN_TOP2_FUNCS.contains(&tgt.as_str()) {
        return None;
    }
    let zw = wf.zipf(typed);
    let target_z = wf.zipf(&tgt);
    if !(zw > 0.0 && zw <= 3.65 && (target_z - zw) >= 2.90) {
        return None;
    }

    let mut rivals: FxHashSet<String> = FxHashSet::default();
    rivals.insert(tgt.clone());
    for (cw, zc) in det.typo_engine(Layout::Us).index.retrieve(typed, 24) {
        if cw != typed && zc >= 3.5 && keyboard_align(typed, &cw, Layout::Us).dl_ops <= 1 {
            rivals.insert(cw);
        }
    }
    for ch in typed.chars() {
        if ch == 'a' || ch == 'i' {
            rivals.insert(ch.to_string());
        }
    }
    let mut cand_list: Vec<String> = rivals.into_iter().collect();
    cand_list.sort();

    let mut cand_words = Vec::with_capacity(cand_list.len() + 1);
    cand_words.push(typed.to_string());
    cand_words.extend(cand_list.iter().cloned());
    let lps_both = ctx_lm.score_candidates(prev_words, &cand_words, &[next_word.to_string()]);
    let lp_orig_both = lps_both[0];

    let mut ranked: Vec<(f32, &str)> = cand_list
        .iter()
        .zip(lps_both.iter().skip(1))
        .map(|(w, &lp)| (lp, w.as_str()))
        .collect();
    ranked.sort_by(|a, b| b.0.total_cmp(&a.0));

    let (best_lp, best_w) = ranked[0];
    if best_w != tgt.as_str() {
        return None;
    }
    let sec_lp = if ranked.len() > 1 { ranked[1].0 } else { -99.0 };
    let gain = best_lp - lp_orig_both;
    let margin = best_lp - sec_lp;

    let lps_left = ctx_lm.score_candidates(prev_words, &[typed.to_string(), best_w.to_string()], &[]);
    let lp_left_best = lps_left[1];
    let left_gain = lp_left_best - lps_left[0];
    let right_gain = (best_lp - lp_left_best) - (lp_orig_both - lps_left[0]);

    let ok = if prev_words.is_empty() {
        best_lp >= -9.0
            && lp_left_best >= -4.5
            && gain >= 14.5
            && left_gain >= 9.5
            && right_gain >= 4.5
            && margin >= 8.0
    } else {
        best_lp >= -8.8
            && lp_left_best >= -4.5
            && gain >= 13.8
            && left_gain >= 9.0
            && right_gain >= 4.2
            && margin >= 8.0
    };
    if !ok {
        return None;
    }

    Some(ContextSuggestion {
        target: best_w.to_string(),
        ctx_lp: best_lp,
        ctx_gain: gain,
        margin,
    })
}

fn resolve_trigram(
    det: &LanguageDetector,
    ctx_lm: &ContextGRULM,
    layout: Layout,
    prev_words: &[String],
    typed: &str,
    next_word: &str,
) -> Option<ContextSuggestion> {
    let wf = det.wf(layout);
    let lm = det.lm(layout);
    let engine = det.typo_engine(layout);
    let t_chars: Vec<char> = typed.chars().collect();
    let t_len = t_chars.len();

    // Hebrew 2-char swap trigram (e.g. 'לש' -> 'של')
    if layout == Layout::Il && t_len == 2 && !prev_words.is_empty() && !next_word.is_empty() {
        if !t_chars.iter().all(|&c| is_he_letter(c) && !is_he_sofit(c)) {
            return None;
        }
        if t_chars[0] == t_chars[1] {
            return None;
        }
        let tgt: String = [t_chars[1], t_chars[0]].iter().collect();
        let zw2 = wf.zipf(typed);
        if !(zw2 > 0.0 && zw2 <= 4.3) {
            return None;
        }
        let zt2 = wf.zipf(&tgt);
        if zt2 < 6.0 || (zt2 - zw2) < 2.5 {
            return None;
        }
        let mut cands_list = vec![tgt.clone()];
        for (cw, zc) in engine.index.retrieve(typed, 24) {
            if cw != typed && cw != tgt && zc >= 4.0 && keyboard_align(typed, &cw, Layout::Il).dl_ops <= 1 {
                cands_list.push(cw);
            }
        }
        let mut all_cands = Vec::with_capacity(cands_list.len() + 1);
        all_cands.push(typed.to_string());
        all_cands.extend(cands_list.iter().cloned());
        let lps_both = ctx_lm.score_candidates(prev_words, &all_cands, &[next_word.to_string()]);
        let mut best_idx = 1usize;
        for i in 2..lps_both.len() {
            if lps_both[i] > lps_both[best_idx] {
                best_idx = i;
            }
        }
        let best_w = &cands_list[best_idx - 1];
        if best_w != &tgt {
            return None;
        }
        let best_lp = lps_both[best_idx];
        let other_max = lps_both
            .iter()
            .enumerate()
            .skip(1)
            .filter(|&(i, _)| i != best_idx)
            .map(|(_, &v)| v)
            .fold(f32::NEG_INFINITY, f32::max);
        let margin = best_lp - if other_max.is_finite() { other_max } else { -99.0 };
        let best_gain = best_lp - lps_both[0];
        let lps_left = ctx_lm.score_candidates(prev_words, &[typed.to_string(), tgt.clone()], &[]);
        let left_gain = lps_left[1] - lps_left[0];
        let right_gain = (best_lp - lps_left[1]) - (lps_both[0] - lps_left[0]);
        if best_lp >= -10.5 && best_gain >= 10.8 && left_gain >= 3.0 && right_gain >= 5.0 && margin >= 3.0 {
            return Some(ContextSuggestion {
                target: tgt,
                ctx_lp: best_lp,
                ctx_gain: best_gain,
                margin,
            });
        }
        return None;
    }

    if prev_words.is_empty() || next_word.is_empty() || !(3..=6).contains(&t_len) {
        return None;
    }
    let zw = wf.zipf(typed);
    if zw == 0.0 || zw >= 5.6 {
        return None;
    }

    let cands = engine.index.retrieve(typed, 14);
    let mut cheap_std = Vec::new();
    let mut cheap_strong_swap = Vec::new();
    let min_dz = if zw >= 5.0 { 1.5 } else { 2.0 };

    for (cw, zc) in cands {
        let cw_chars: Vec<char> = cw.chars().collect();
        let cw_len = cw_chars.len();
        if zc >= 5.5 && (zc - zw) >= min_dz {
            let al = keyboard_align(typed, &cw, layout);
            let is_swap_or_ins = al.dl_ops == 1
                && (al.swap_xhand + al.swap_shand + al.ins_adj + al.ins_dbl_adj) == 1
                && al.cost <= 0.60;
            let is_webnoise_omit = al.dl_ops == 1
                && al.del_cnt == 1
                && al.cost <= 0.90
                && t_len >= 4
                && zw <= 2.5
                && (zc - zw) >= 3.0;
            let is_webnoise_anagram2 = if layout == Layout::Us
                && zw > 0.0
                && zw <= 2.0
                && t_len >= 4
                && cw_len == t_len
                && al.dl_ops == 2
                && (al.swap_xhand + al.swap_shand) == 2
                && al.cost <= 1.05
                && zc >= 5.8
                && (zc - zw) >= 3.8
            {
                let mut st = t_chars.clone();
                let mut sc = cw_chars.clone();
                st.sort_unstable();
                sc.sort_unstable();
                st == sc
            } else {
                false
            };
            let mut is_webnoise_echo = false;
            if layout == Layout::Us
                && zw > 0.0
                && zw <= 1.8
                && t_len == cw_len + 1
                && (4..=6).contains(&t_len)
                && zc >= 6.0
                && (zc - zw) >= 4.2
                && al.dl_ops == 1
                && al.ins_echo == 1
                && al.cost <= 0.75
            {
                for idx_e in 0..t_len {
                    let mut s = String::with_capacity(typed.len());
                    for &ch in &t_chars[..idx_e] {
                        s.push(ch);
                    }
                    for &ch in &t_chars[idx_e + 1..] {
                        s.push(ch);
                    }
                    if s == cw {
                        let prev_same = idx_e > 0 && t_chars[idx_e] == t_chars[idx_e - 1];
                        let next_same = idx_e + 1 < t_len && t_chars[idx_e] == t_chars[idx_e + 1];
                        if !prev_same && !next_same {
                            is_webnoise_echo = true;
                            break;
                        }
                    }
                }
            }
            if is_swap_or_ins || is_webnoise_omit || is_webnoise_anagram2 || is_webnoise_echo {
                cheap_std.push((cw, zc, al, !is_webnoise_echo));
            }
        } else if t_len >= 4 && zc >= 5.0 && (zc - zw) >= 1.5 {
            let al = keyboard_align(typed, &cw, layout);
            if al.dl_ops == 1 && (al.swap_xhand + al.swap_shand) == 1 && al.cost <= 0.60 {
                cheap_strong_swap.push((cw, zc, al, false));
            }
        }
    }

    let mut cheap = cheap_std;
    cheap.extend(cheap_strong_swap);
    cheap.truncate(5);

    if !cheap.is_empty() {
        let mut cand_words = Vec::with_capacity(cheap.len() + 1);
        cand_words.push(typed.to_string());
        for (cw, _, _, _) in &cheap {
            cand_words.push(cw.clone());
        }
        let lps_both = ctx_lm.score_candidates(prev_words, &cand_words, &[next_word.to_string()]);
        let lp_w_both = lps_both[0];
        let mut scored: Vec<_> = cheap
            .into_iter()
            .zip(lps_both.into_iter().skip(1))
            .map(|((cw, zc, al, is_std), lp_c)| (lp_c - 2.0 * al.cost, lp_c, lp_c - lp_w_both, cw, zc, al, is_std))
            .collect();
        scored.sort_by(|a, b| b.0.total_cmp(&a.0));

        let (best_s, best_lp, best_gain, ref best_w, best_z, best_al, best_is_std) = scored[0];
        let sec_s = if scored.len() > 1 { scored[1].0 } else { -99.0 };
        let margin = best_s - sec_s;
        let min_lp = if layout == Layout::Il { -9.2 } else { -9.8 };

        let lps_left = ctx_lm.score_candidates(prev_words, &[typed.to_string(), best_w.clone()], &[]);
        let lp_left_best = lps_left[1];
        let left_gain = lp_left_best - lps_left[0];
        let right_gain = (best_lp - lp_left_best) - (lp_w_both - lps_left[0]);

        let ok_real = best_is_std
            && best_al.dl_ops == 1
            && best_gain >= 10.2
            && best_lp >= min_lp
            && margin >= 2.5
            && left_gain >= 5.5
            && right_gain >= 1.5;
        let ok_webnoise = best_is_std
            && zw <= 2.0
            && (best_z - zw) >= 3.0
            && best_gain >= 11.5
            && margin >= 4.0
            && lp_left_best >= -8.0
            && left_gain >= 7.0
            && right_gain >= 2.0;
        let ok_strong_swap = !best_is_std
            && t_len >= 4
            && best_al.dl_ops == 1
            && (best_al.swap_xhand + best_al.swap_shand) == 1
            && best_lp >= -8.5
            && best_gain >= 18.0
            && margin >= 4.0
            && left_gain >= 8.0
            && right_gain >= 8.0;
        let ok_webnoise_echo = !best_is_std
            && layout == Layout::Us
            && zw <= 1.8
            && best_z >= 6.0
            && (best_z - zw) >= 4.2
            && best_al.dl_ops == 1
            && best_al.ins_echo == 1
            && best_gain >= 14.0
            && margin >= 4.0
            && lp_left_best >= -4.5
            && left_gain >= 9.0
            && right_gain >= 2.5;
        let ok_uneng_swap = if best_is_std
            && layout == Layout::Us
            && (4..=6).contains(&t_len)
            && zw > 0.0
            && zw <= 2.8
            && best_z >= 5.5
            && (best_z - zw) >= 3.0
            && best_al.dl_ops == 1
            && (best_al.swap_xhand + best_al.swap_shand) == 1
            && lp_left_best >= -8.5
            && left_gain >= 7.5
            && right_gain >= 3.0
            && best_gain >= 11.0
            && margin >= 3.0
        {
            let cur_lm_usw = lm.mean_log_prob(typed);
            cur_lm_usw <= -3.20 && (lm.mean_log_prob(best_w) - cur_lm_usw) >= 1.0
        } else {
            false
        };

        if ok_real || ok_webnoise || ok_strong_swap || ok_webnoise_echo || ok_uneng_swap {
            return Some(ContextSuggestion {
                target: best_w.clone(),
                ctx_lp: best_lp,
                ctx_gain: best_gain,
                margin,
            });
        }
    }

    // Fallback for EN pure doubled-letter repeats ('iss' -> 'is') and single adjacent-key subs ('sas' -> 'was')
    if layout == Layout::Us {
        let cands24 = engine.index.retrieve(typed, 24);
        let mut dbl_targets: FxHashMap<String, f32> = FxHashMap::default();
        let mut sub_targets: FxHashMap<String, f32> = FxHashMap::default();
        let mut rivals: FxHashSet<String> = FxHashSet::default();
        for (cw, zc) in cands24 {
            if cw == typed || zc < 3.5 {
                continue;
            }
            let al = keyboard_align(typed, &cw, Layout::Us);
            if al.dl_ops <= 1 {
                rivals.insert(cw.clone());
                if prev_words.len() >= 2
                    && al.dl_ops == 1
                    && t_len == 3
                    && typed != "soo"
                    && typed != "noo"
                    && t_len == cw.len() + 1
                    && zc >= 5.5
                    && (zc - zw) >= 2.0
                    && (0..t_len - 1).any(|i| {
                        t_chars[i] == t_chars[i + 1]
                            && format!("{}{}", &typed[..i], &typed[i + 1..]) == cw
                    })
                {
                    dbl_targets.insert(cw, zc);
                } else if zw <= 4.2
                    && cw.len() == t_len
                    && zc >= 5.7
                    && (zc - zw) >= 2.2
                    && al.dl_ops == 1
                    && al.sub_adj == 1
                {
                    sub_targets.insert(cw, zc);
                }
            }
        }
        if !dbl_targets.is_empty() || !sub_targets.is_empty() {
            rivals.extend(dbl_targets.keys().cloned());
            rivals.extend(sub_targets.keys().cloned());
            let mut cand_list: Vec<String> = rivals.into_iter().collect();
            cand_list.sort();
            let mut cand_words = Vec::with_capacity(cand_list.len() + 1);
            cand_words.push(typed.to_string());
            cand_words.extend(cand_list.iter().cloned());
            let lps_both = ctx_lm.score_candidates(prev_words, &cand_words, &[next_word.to_string()]);
            let lp_typed_both = lps_both[0];
            let mut ranked_fb: Vec<(f32, &str)> = cand_list
                .iter()
                .zip(lps_both.iter().skip(1))
                .map(|(w, &lp)| (lp, w.as_str()))
                .collect();
            ranked_fb.sort_by(|a, b| b.0.total_cmp(&a.0));

            let (best_lp, best_w) = ranked_fb[0];
            let sec_lp = if ranked_fb.len() > 1 { ranked_fb[1].0 } else { -99.0 };
            let margin = best_lp - sec_lp;
            let best_gain = best_lp - lp_typed_both;

            if dbl_targets.contains_key(best_w) || sub_targets.contains_key(best_w) {
                let lps_left = ctx_lm.score_candidates(prev_words, &[typed.to_string(), best_w.to_string()], &[]);
                let lp_left_best = lps_left[1];
                let left_gain = lp_left_best - lps_left[0];
                let right_gain = (best_lp - lp_left_best) - (lp_typed_both - lps_left[0]);
                if let Some(&_zc) = dbl_targets.get(best_w) {
                    if best_lp >= -8.5
                        && lp_left_best >= -5.2
                        && best_gain >= 15.5
                        && left_gain >= 5.0
                        && right_gain >= 8.5
                        && margin >= 3.5
                    {
                        return Some(ContextSuggestion {
                            target: best_w.to_string(),
                            ctx_lp: best_lp,
                            ctx_gain: best_gain,
                            margin,
                        });
                    }
                } else if let Some(&zc) = sub_targets.get(best_w) {
                    let ok_sub_std = zc >= 6.0
                        && best_lp >= -8.8
                        && lp_left_best >= -4.8
                        && best_gain >= 12.5
                        && left_gain >= 7.5
                        && right_gain >= 2.5
                        && margin >= 3.5;
                    let ok_sub_strong = zc >= 5.7
                        && best_lp >= -8.8
                        && lp_left_best >= -5.2
                        && best_gain >= 13.5
                        && left_gain >= 10.0
                        && right_gain >= 2.0
                        && margin >= 4.0;
                    if ok_sub_std || ok_sub_strong {
                        return Some(ContextSuggestion {
                            target: best_w.to_string(),
                            ctx_lp: best_lp,
                            ctx_gain: best_gain,
                            margin,
                        });
                    }
                }
            }
        }
    }

    None
}

// ============================================================================
// Public Entrypoint 1: Missing-Space Typo Splitting
// ============================================================================

/// Split a missed-space merge of two high-frequency words in the same layout
/// (e.g. `thisnew` -> `this new`, `ofthe` -> `of the`, `wantto` -> `want to`,
/// `ptalon` -> `ptal on`, `goingto` -> `going to`, `שלוםעולם` -> `שלום עולם`).
/// Conservative by design (0.00% FP on real dictionary words, tech compounds, and code).
pub fn suggest_missing_space_typo(
    det: &LanguageDetector,
    keys: &[KeyStroke],
    layout: Layout,
) -> Option<TypoDecision> {
    if !(4..=28).contains(&keys.len()) {
        return None;
    }

    let word = render_keystrokes(keys, layout);
    if word.is_empty() || has_non_prose_char(&word) || word.starts_with('-') {
        return None;
    }
    if layout == Layout::Us && (word.starts_with(':') || is_camel_case(&word) || py_isupper(&word)) {
        return None;
    }

    let (core_start, core_end) = strip_outer_punct_bounds(&word, layout);
    let core = &word[core_start..core_end];
    if !is_clean_script_token(core, layout) {
        return None;
    }
    if core.contains('\'') || core.contains('"') || core.contains('-') {
        return None;
    }
    let word_lower = word.to_lowercase();
    let core_lower = core.to_lowercase();
    if det.ignore_words.contains(&word_lower) || det.ignore_words.contains(&core_lower) {
        return None;
    }

    let core_chars: Vec<char> = core.chars().collect();
    let core_len = core_chars.len();
    let is_title;
    let low: String;

    if layout == Layout::Us {
        let is_short_leading_a = core_len == 4
            && py_islower(core)
            && core_chars[0] == 'a'
            && !matches!(core_chars[1], 'a' | 'e' | 'i' | 'o' | 'u')
            && !core.ends_with('s');
        if core_len < 5
            && !is_short_leading_a
            && !EN_SPLIT_TRAILING_A.contains(&core)
            && !EN_SPLIT_LEADING_I.contains(&core)
        {
            return None;
        }
        is_title = is_title_case(core);
        if !(py_islower(core) || is_title) {
            return None;
        }
        low = core.to_lowercase();
        if EN_SPLIT_BLOCK.contains(&low.as_str()) {
            return None;
        }
    } else {
        if core_len < 4 {
            return None;
        }
        is_title = false;
        low = core.to_string();
    }

    let wf = det.wf(layout);
    let lm = det.lm(layout);
    let cur_z = wf.zipf(&low);
    let w_lm = lm.mean_log_prob(&low);
    let mut best: Option<(f32, String, String, f32, f32, f32)> = None;

    if layout == Layout::Us {
        if cur_z >= 3.5 {
            return None;
        }
        let low_len = low.len();
        if low_len >= 5 {
            for i in 2..low_len - 1 {
                let a = &low[..i];
                let b = &low[i..];
                if a == b {
                    continue;
                }
                let mut b_out = b.to_string();
                let za = wf.zipf(a);
                let mut zb = wf.zipf(b);
                let mut ok = false;
                let mut dlm = 0.0f32;

                // Path 4: non-compounding English adverb + word (with classic misspelling fix)
                if cur_z <= 1.5 && EN_ADVERB_PREFIXES.contains(&a) && b.len() >= 3 {
                    let b_fixed = lookup_en_common_misspelling(b).unwrap_or(b);
                    let zb_out = wf.zipf(b_fixed);
                    if zb_out >= 3.0 {
                        dlm = ((lm.mean_log_prob(a) * a.len() as f32
                            + lm.mean_log_prob(b_fixed) * b_fixed.len() as f32)
                            / low_len as f32)
                            - w_lm;
                        if dlm >= 0.15 {
                            b_out = b_fixed.to_string();
                            zb = zb_out;
                            ok = true;
                        }
                    }
                }

                // Path 5: OOV 8+ char merge of function/adverb prefix + minor typo in right half
                if !ok
                    && cur_z == 0.0
                    && low_len >= 8
                    && zb == 0.0
                    && b.len() >= 5
                    && (EN_SPLIT_LEFT.contains(&a) || EN_ADVERB_PREFIXES.contains(&a))
                    && compound_zipf(det, &low, Layout::Us) < 3.5
                {
                    if let Some(b_ks) = string_to_keystrokes(b, Layout::Us) {
                        if let Some(b_fix) = det.suggest_minor_typo(&b_ks, Layout::Us, &[]) {
                            let b_fix_z = wf.zipf(&b_fix.to_text);
                            if b_fix_z >= 4.2 && b_fix.to_text != b {
                                let b_cand = b_fix.to_text;
                                dlm = ((lm.mean_log_prob(a) * a.len() as f32
                                    + lm.mean_log_prob(&b_cand) * b_cand.len() as f32)
                                    / low_len as f32)
                                    - w_lm;
                                if dlm >= 0.35 {
                                    b_out = b_cand;
                                    zb = b_fix_z;
                                    ok = true;
                                }
                            }
                        }
                    }
                }

                // Path 5b: OOV 8+ char merge of function word + compound/medium-freq word
                if !ok && cur_z == 0.0 && low_len >= 8 && b.len() >= 6 && EN_SPLIT_LEFT.contains(&a)
                {
                    let zb_comp = if zb == 0.0 {
                        compound_zipf(det, b, Layout::Us)
                    } else {
                        0.0
                    };
                    if zb_comp >= 4.0 || (3.5..5.2).contains(&zb) {
                        dlm = ((lm.mean_log_prob(a) * a.len() as f32
                            + lm.mean_log_prob(b) * b.len() as f32)
                            / low_len as f32)
                            - w_lm;
                        if (zb_comp >= 4.0 && dlm >= 0.40) || (zb >= 3.5 && dlm >= 0.45) {
                            zb = zb.max(zb_comp);
                            ok = true;
                        }
                    }
                }

                // Path 5c: Lowercase OOV 8+ char merge of function word + 5-char high-freq word
                if !ok
                    && !is_title
                    && cur_z == 0.0
                    && low_len >= 8
                    && b.len() == 5
                    && EN_SPLIT_LEFT.contains(&a)
                    && (4.5..5.2).contains(&zb)
                {
                    dlm = ((lm.mean_log_prob(a) * a.len() as f32
                        + lm.mean_log_prob(b) * b.len() as f32)
                        / low_len as f32)
                        - w_lm;
                    if dlm >= 0.45 {
                        ok = true;
                    }
                }

                // Path 5d: Lowercase OOV 8+ char merge of 5+ char common word + right function word
                if !ok
                    && !is_title
                    && cur_z == 0.0
                    && low_len >= 8
                    && a.len() >= 5
                    && EN_SPLIT_RIGHT.contains(&b)
                    && za >= 4.5
                {
                    dlm = ((lm.mean_log_prob(a) * a.len() as f32
                        + lm.mean_log_prob(b) * b.len() as f32)
                        / low_len as f32)
                        - w_lm;
                    if dlm >= 0.45 {
                        ok = true;
                    }
                }

                if !ok {
                    if za < 4.2 || zb < 4.2 {
                        continue;
                    }
                    dlm = ((lm.mean_log_prob(a) * a.len() as f32
                        + lm.mean_log_prob(b) * b.len() as f32)
                        / low_len as f32)
                        - w_lm;

                    // Path 1: Both halves closed-class function words
                    if is_en_func_both(a)
                        && is_en_func_both(b)
                        && b != "of"
                        && !(a == "for" && (b == "all" || b == "each"))
                        && ((za.min(zb) >= 6.4 && dlm >= 0.35)
                            || (cur_z < 2.1 && za.min(zb) >= 6.0 && dlm >= 0.25))
                    {
                        ok = true;
                    }
                    // Path 2a: Non-compounding left function word + common content word
                    else if cur_z <= 1.85 && EN_SPLIT_LEFT.contains(&a) && b.len() >= 3 {
                        let min_zb = if EN_DEMONSTRATIVES.contains(&a) { 4.2 } else { 5.2 };
                        let min_dlm = if EN_DEMONSTRATIVES.contains(&a) { 0.25 } else { 0.40 };
                        if zb >= min_zb && dlm >= min_dlm {
                            ok = true;
                        }
                    }
                    // Path 2b: Common content word + non-compounding right function word
                    else if cur_z <= 1.85 && EN_SPLIT_RIGHT.contains(&b) && a.len() >= 3 {
                        let (min_za, min_dlm) = if b == "than" && !is_title {
                            (4.9, 0.20)
                        } else if EN_DEMONSTRATIVES.contains(&b) {
                            (4.6, 0.25)
                        } else {
                            (5.2, 0.40)
                        };
                        if za >= min_za && dlm >= min_dlm {
                            ok = true;
                        }
                    }
                    // Path 3: Common verb/infinitive phrase + 'to'
                    else if cur_z <= 1.6
                        && b == "to"
                        && EN_VERB_TO_STEMS.contains(&a)
                        && dlm >= 0.40
                    {
                        ok = true;
                    }
                    // Path 3b: Strictly OOV lowercase common word + 'one'
                    else if !is_title
                        && cur_z == 0.0
                        && b == "one"
                        && a.len() >= 3
                        && za >= 4.6
                        && dlm >= 0.35
                    {
                        ok = true;
                    }
                    // Path 3c: Strictly OOV 9+ char lowercase verb/word + 'it'
                    else if !is_title
                        && cur_z == 0.0
                        && b == "it"
                        && a.len() >= 7
                        && za >= 4.0
                        && dlm >= 0.35
                        && compound_zipf(det, &low, Layout::Us) < 3.5
                    {
                        let w2z = &det.typo_engine(Layout::Us).index.word_to_zipf;
                        if !is_valid_morph_form(&low, Layout::Us, w2z, false)
                            && !has_en_dl1_rival(det, &low, 3.0)
                        {
                            ok = true;
                        }
                    }
                }

                if ok {
                    let score = za.min(zb) + dlm;
                    if best.as_ref().map_or(true, |b_cur| score > b_cur.0) {
                        best = Some((score, a.to_string(), b_out, za, zb, dlm));
                    }
                }
            }
        }

        // Trailing 'a' unambiguous merges ('seea' -> 'see a')
        if best.is_none() && !is_title && EN_SPLIT_TRAILING_A.contains(&low.as_str()) {
            let a_ta = &low[..low_len - 1];
            let za_ta = wf.zipf(a_ta);
            let zb_ta = wf.zipf("a");
            let dlm_ta = ((lm.mean_log_prob(a_ta) * a_ta.len() as f32 + lm.mean_log_prob("a"))
                / low_len as f32)
                - w_lm;
            best = Some((
                za_ta.min(zb_ta) + dlm_ta,
                a_ta.to_string(),
                "a".to_string(),
                za_ta,
                zb_ta,
                dlm_ta,
            ));
        }

        // Leading 'i' unambiguous merges ('ihave' -> 'i have')
        if best.is_none() && !is_title && EN_SPLIT_LEADING_I.contains(&low.as_str()) {
            let b_li = &low[1..];
            let za_li = wf.zipf("i");
            let zb_li = wf.zipf(b_li);
            let dlm_li = ((lm.mean_log_prob("i") + lm.mean_log_prob(b_li) * b_li.len() as f32)
                / low_len as f32)
                - w_lm;
            best = Some((
                za_li.min(zb_li) + dlm_li,
                "i".to_string(),
                b_li.to_string(),
                za_li,
                zb_li,
                dlm_li,
            ));
        }

        // Generalized leading 'i' + consonant-initial high-freq word
        if best.is_none()
            && !is_title
            && low_len >= 5
            && low.as_bytes()[0] == b'i'
            && !matches!(low.as_bytes()[1], b'a' | b'e' | b'i' | b'o' | b'u')
            && cur_z <= 2.2
            && w_lm <= -3.15
        {
            let b_li = &low[1..];
            let zb_li = wf.zipf(b_li);
            if zb_li >= 5.5 {
                let za_li = wf.zipf("i");
                let dlm_li = ((lm.mean_log_prob("i") + lm.mean_log_prob(b_li) * b_li.len() as f32)
                    / low_len as f32)
                    - w_lm;
                if dlm_li >= 1.00 {
                    best = Some((
                        za_li.min(zb_li) + dlm_li,
                        "i".to_string(),
                        b_li.to_string(),
                        za_li,
                        zb_li,
                        dlm_li,
                    ));
                }
            }
        }

        // Leading 'a' + singular consonant-initial word ('ascene' -> 'a scene', 'afew' -> 'a few')
        if best.is_none()
            && !is_title
            && low_len >= 4
            && low.as_bytes()[0] == b'a'
            && !matches!(low.as_bytes()[1], b'a' | b'e' | b'i' | b'o' | b'u')
            && !low.ends_with('s')
            && ((cur_z == 0.0 && low_len >= 5 && w_lm <= -2.25) || (cur_z <= 2.2 && w_lm <= -3.40))
        {
            let b_la = &low[1..];
            let zb_la = wf.zipf(b_la);
            let strict_short_a = cur_z > 0.0 || low_len == 4;
            let min_zb_la = if strict_short_a { 5.2 } else { 4.8 };
            let min_dlm_la = if strict_short_a { 0.80 } else { 0.05 };
            if zb_la >= min_zb_la {
                let za_la = wf.zipf("a");
                let dlm_la = ((lm.mean_log_prob("a") + lm.mean_log_prob(b_la) * b_la.len() as f32)
                    / low_len as f32)
                    - w_lm;
                if dlm_la >= min_dlm_la {
                    best = Some((
                        za_la.min(zb_la) + dlm_la,
                        "a".to_string(),
                        b_la.to_string(),
                        za_la,
                        zb_la,
                        dlm_la,
                    ));
                }
            }
        }

        // Thumb-slip 'b' instead of Space ('inbthe' -> 'in the', 'bebable' -> 'be able')
        if best.is_none()
            && !is_title
            && cur_z == 0.0
            && low_len >= 6
            && low[2..low_len - 2].contains('b')
            && compound_zipf(det, &low, Layout::Us) < 3.5
            && w_lm <= -2.00
        {
            for i in 2..low_len - 2 {
                if low.as_bytes()[i] != b'b' {
                    continue;
                }
                let a_b = &low[..i];
                let b_b = &low[i + 1..];
                if !is_en_func_both(a_b) && !is_en_func_both(b_b) {
                    continue;
                }
                let za_b = wf.zipf(a_b);
                let zb_b = wf.zipf(b_b);
                if za_b.min(zb_b) < 5.3 || za_b.max(zb_b) < 6.4 {
                    continue;
                }
                if wf.zipf(&format!("{a_b}b")) >= 3.5 || wf.zipf(&format!("b{b_b}")) >= 3.5 {
                    continue;
                }
                let dlm_b = ((lm.mean_log_prob(a_b) * a_b.len() as f32
                    + lm.mean_log_prob(b_b) * b_b.len() as f32)
                    / (a_b.len() + b_b.len()) as f32)
                    - w_lm;
                if dlm_b >= -0.20 {
                    let score_b = za_b.min(zb_b) + dlm_b;
                    if best.as_ref().map_or(true, |b_cur| score_b > b_cur.0) {
                        best = Some((score_b, a_b.to_string(), b_b.to_string(), za_b, zb_b, dlm_b));
                    }
                }
            }
        }

        // Lowercase dev/chat acronym + function/high-freq word ('ptalon' -> 'ptal on')
        if best.is_none() && !is_title && cur_z == 0.0 && low_len >= 6 {
            for &a_ac in EN_LOWER_ACRONYM_TARGETS {
                if !low.starts_with(a_ac)
                    || low_len < a_ac.len() + 2
                    || det.ignore_words.contains(a_ac)
                {
                    continue;
                }
                let b_ac = &low[a_ac.len()..];
                if det.ignore_words.contains(b_ac) {
                    continue;
                }
                let zb_ac = wf.zipf(b_ac);
                if !is_en_func_both(b_ac) && !(b_ac.len() >= 4 && zb_ac >= 4.8) {
                    continue;
                }
                if !has_en_dl1_rival(det, &low, 3.0) {
                    let za_ac = wf.zipf(a_ac);
                    let dlm_ac = ((lm.mean_log_prob(a_ac) * a_ac.len() as f32
                        + lm.mean_log_prob(b_ac) * b_ac.len() as f32)
                        / low_len as f32)
                        - w_lm;
                    let score_ac = zb_ac + dlm_ac;
                    if best.as_ref().map_or(true, |b_cur| score_ac > b_cur.0) {
                        best = Some((
                            score_ac,
                            a_ac.to_string(),
                            b_ac.to_string(),
                            za_ac,
                            zb_ac,
                            dlm_ac,
                        ));
                    }
                }
            }
        }
    } else {
        // Hebrew missing-space splitting
        if cur_z >= 1.8 {
            return None;
        }
        let low_chars: Vec<char> = low.chars().collect();
        let low_len = low_chars.len();
        let has_internal_sofit = low_chars[..low_len - 1].iter().any(|&c| is_he_sofit(c));
        for i in 2..low_len - 1 {
            let a_chars = &low_chars[..i];
            let b_chars = &low_chars[i..];
            if a_chars[..a_chars.len() - 1].iter().any(|&c| is_he_sofit(c))
                || b_chars[..b_chars.len() - 1].iter().any(|&c| is_he_sofit(c))
            {
                continue;
            }
            let a: String = a_chars.iter().collect();
            let b: String = b_chars.iter().collect();
            let za = wf.zipf(&a);
            let zb = wf.zipf(&b);
            if za.min(zb) < 4.5 {
                continue;
            }
            let dlm = ((lm.mean_log_prob(&a) * a_chars.len() as f32
                + lm.mean_log_prob(&b) * b_chars.len() as f32)
                / low_len as f32)
                - w_lm;
            let sc = *a_chars.last().unwrap();
            let sofit_at_split = is_he_sofit(sc);
            if sofit_at_split {
                if dlm >= 0.60 {
                    let a_prefix: String = a_chars[..a_chars.len() - 1].iter().collect();
                    let mut sofit_rival_z = 0.0f32;
                    if let Some(med_ch) = he_sofit_to_medial(sc) {
                        sofit_rival_z = wf.zipf(&format!("{a_prefix}{med_ch}{b}"));
                    }
                    for adj_ch in il_sofit_adj_non_sofit(sc) {
                        let az = wf.zipf(&format!("{a_prefix}{adj_ch}{b}"));
                        if az > sofit_rival_z {
                            sofit_rival_z = az;
                        }
                    }
                    if sofit_rival_z >= 4.0 {
                        if let Some(ctx_he) = det.ctx(Layout::Il) {
                            let lp_ab = ctx_he.score_candidates(&[a.clone()], &[b.clone()], &[])[0];
                            if lp_ab <= -7.0 {
                                continue;
                            }
                        }
                    }
                    let score = za.min(zb) + dlm;
                    if best.as_ref().map_or(true, |b_cur| score > b_cur.0) {
                        best = Some((score, a, b, za, zb, dlm));
                    }
                }
            } else if !has_internal_sofit {
                if cur_z == 0.0 && za.min(zb) >= 5.2 && dlm >= 0.75 && w_lm <= -2.75 {
                    let score = za.min(zb) + dlm;
                    if best.as_ref().map_or(true, |b_cur| score > b_cur.0) {
                        best = Some((score, a, b, za, zb, dlm));
                    }
                }
            }
        }
    }

    let (_, a, b, za, zb, dlm) = best?;
    let lead = &word[..core_start];
    let trail = &word[core_end..];
    let fixed1 = format!("{lead}{}", if is_title { capitalize_first(&a) } else { a });
    let fixed2 = format!("{b}{trail}");
    if string_to_keystrokes(&fixed1, layout).is_none() || string_to_keystrokes(&fixed2, layout).is_none() {
        return None;
    }

    Some(TypoDecision {
        layout,
        from_text: word,
        to_text: format!("{fixed1} {fixed2}"),
        kind: "split".to_string(),
        reason: format!("typo:split(z:{cur_z:.1}->{za:.1}+{zb:.1}, Δlm:{dlm:+.2})"),
    })
}

// ============================================================================
// Public Entrypoint 2: Space-Shift & Accidental-Space Merge Typos
// ============================================================================

/// Fix a 1-char shifted space across two adjacent words in the same layout
/// (e.g. `creat ebias` -> `create bias`, `mak esure` -> `make sure`, `workw ith` -> `work with`,
/// `t he` -> `the`, `can t` -> `can't`, `that 's` -> `that's`, `שלו םעולם` -> `שלום עולם`).
/// Conservative (~0.00% FP on real words, names & code).
pub fn suggest_space_shift_typo(
    det: &LanguageDetector,
    prev_keys: &[KeyStroke],
    cur_keys: &[KeyStroke],
    layout: Layout,
    prev_context_words: &[String],
    open_single_quote: bool,
) -> Option<TypoDecision> {
    if !(1..=24).contains(&prev_keys.len()) || !(1..=24).contains(&cur_keys.len()) {
        return None;
    }

    let w1 = render_keystrokes(prev_keys, layout);
    let w2 = render_keystrokes(cur_keys, layout);
    if w1.is_empty() || w2.is_empty() {
        return None;
    }
    if has_non_prose_char(&w1) || has_non_prose_char(&w2) || w1.starts_with('-') || w2.starts_with('-') {
        return None;
    }
    if layout == Layout::Us
        && (is_camel_case(&w1)
            || is_camel_case(&w2)
            || (w1.chars().count() >= 2 && py_isupper(&w1))
            || (w2.chars().count() >= 2 && py_isupper(&w2)))
    {
        return None;
    }

    let lead_chars = match layout {
        Layout::Us => OUTER_LEAD_US,
        Layout::Il => OUTER_LEAD_IL,
    };
    let trail_chars = match layout {
        Layout::Us => OUTER_TRAIL_US,
        Layout::Il => OUTER_TRAIL_IL,
    };

    let mut p1_start = 0usize;
    for (idx, ch) in w1.char_indices() {
        if lead_chars.contains(ch) {
            p1_start = idx + ch.len_utf8();
        } else {
            break;
        }
    }
    let lead1 = &w1[..p1_start];
    let c1 = &w1[p1_start..];

    let mut p2_end = w2.len();
    for (idx, ch) in w2.char_indices().rev() {
        if trail_chars.contains(ch) {
            p2_end = idx;
        } else {
            break;
        }
    }
    let c2 = &w2[..p2_end];
    let trail2 = &w2[p2_end..];
    if c1.is_empty() || c2.is_empty() {
        return None;
    }

    let wf = det.wf(layout);
    let lm = det.lm(layout);

    // Spaced English apostrophe contractions ('that 's' -> "that's", 'don 't' -> "don't", "I 'm" -> "I'm")
    if layout == Layout::Us
        && !open_single_quote
        && w2.starts_with('\'')
        && !w2.ends_with('\'')
        && !trail2.contains('\'')
        && matches!(c2, "'s" | "'t" | "'m" | "'re" | "'ve" | "'ll" | "'d")
        && is_clean_script_token(c1, Layout::Us)
        && c1.is_ascii()
        && c1.chars().all(|c| c.is_ascii_alphabetic())
        && (py_islower(c1) || is_title_case(c1) || c1 == "I")
        && !det.ignore_words.contains(&w1.to_lowercase())
        && !det.ignore_words.contains(&c1.to_lowercase())
        && !det.ignore_words.contains(&w2.to_lowercase())
    {
        let contr_ap = format!("{}{c2}", c1.to_lowercase());
        if !det.ignore_words.contains(&contr_ap) {
            let tz_ap = wf.zipf(&contr_ap);
            if tz_ap >= 4.8 {
                let is_cap = c1.chars().next().map_or(false, |c| c.is_uppercase());
                let fixed_ap = format!(
                    "{lead1}{}{trail2}",
                    if is_cap { capitalize_first(&contr_ap) } else { contr_ap }
                );
                if string_to_keystrokes(&fixed_ap, layout).is_some() {
                    return Some(TypoDecision {
                        layout,
                        from_text: format!("{w1} {w2}"),
                        to_text: fixed_ap,
                        kind: "space".to_string(),
                        reason: format!("typo:space(spaced-apos, z:{tz_ap:.1})"),
                    });
                }
            }
        }
    }

    if !is_clean_script_token(c1, layout) || !is_clean_script_token(c2, layout) {
        return None;
    }
    if c1.contains('\'')
        || c1.contains('"')
        || c1.contains('-')
        || c2.contains('\'')
        || c2.contains('"')
        || c2.contains('-')
    {
        return None;
    }
    if det.ignore_words.contains(&w1.to_lowercase())
        || det.ignore_words.contains(&c1.to_lowercase())
        || det.ignore_words.contains(&w2.to_lowercase())
        || det.ignore_words.contains(&c2.to_lowercase())
    {
        return None;
    }

    let is_cap1;
    let l1: String;
    let l2: String;
    if layout == Layout::Us {
        let c1_len = c1.chars().count();
        let ok_c1 = py_islower(c1) || is_title_case(c1) || (c1_len == 1 && py_isupper(c1));
        if !ok_c1 || !py_islower(c2) {
            return None;
        }
        is_cap1 = c1.chars().next().map_or(false, |c| c.is_uppercase());
        l1 = c1.to_lowercase();
        l2 = c2.to_lowercase();
    } else {
        is_cap1 = false;
        l1 = c1.to_string();
        l2 = c2.to_string();
    }

    // Spaced English negative contractions ('can t' -> "can't", 'don t' -> "don't")
    if layout == Layout::Us && l2 == "t" && EN_SPACED_NT_STEMS.contains(&l1.as_str()) {
        let contr = format!("{l1}'t");
        let fixed_contr = format!(
            "{lead1}{}{trail2}",
            if is_cap1 { capitalize_first(&contr) } else { contr.clone() }
        );
        if string_to_keystrokes(&fixed_contr, layout).is_some() {
            let tz = wf.zipf(&contr);
            return Some(TypoDecision {
                layout,
                from_text: format!("{w1} {w2}"),
                to_text: fixed_contr,
                kind: "space".to_string(),
                reason: format!("typo:space(spaced-nt, z:{tz:.1})"),
            });
        }
    }

    let l1_chars: Vec<char> = l1.chars().collect();
    let l2_chars: Vec<char> = l2.chars().collect();
    let l1_len = l1_chars.len();
    let l2_len = l2_chars.len();

    // Accidental space inserted 1 char from start or end of a single common English word
    if layout == Layout::Us
        && ((l1_len == 1 && l2_len >= 2) || (l2_len == 1 && l1_len >= 2))
        && !(l1_len == 1 && is_cap1)
    {
        let merged_sp = format!("{l1}{l2}");
        let zm_sp = wf.zipf(&merged_sp);
        let single_ch = if l1_len == 1 { l1.as_str() } else { l2.as_str() };
        let frag_sp = if l1_len == 1 { l2.as_str() } else { l1.as_str() };
        let z_frag_sp = wf.zipf(frag_sp);
        let not_excluded_single = !matches!(single_ch, "a" | "i" | "u" | "x" | "y" | "z");
        let merge_ok = (EN_SPACE_MERGE_PAIRS.contains(&(l1.as_str(), l2.as_str())) && zm_sp >= 5.5)
            || (not_excluded_single
                && z_frag_sp < 3.5
                && zm_sp >= 5.5
                && lm.mean_log_prob(&merged_sp) >= -2.10)
            || (l1_len == 1
                && not_excluded_single
                && l2_len >= 4
                && z_frag_sp == 0.0
                && zm_sp >= 3.8
                && lm.mean_log_prob(&merged_sp) >= -2.35);
        if merge_ok {
            let fixed_m = format!(
                "{lead1}{}{trail2}",
                if is_cap1 { capitalize_first(&merged_sp) } else { merged_sp }
            );
            if string_to_keystrokes(&fixed_m, layout).is_some() {
                return Some(TypoDecision {
                    layout,
                    from_text: format!("{w1} {w2}"),
                    to_text: fixed_m,
                    kind: "space".to_string(),
                    reason: format!("typo:space(merge, z:{zm_sp:.1})"),
                });
            }
        }
    }

    let z1 = wf.zipf(&l1);
    let z2 = wf.zipf(&l2);
    let min_z12 = z1.min(z2);
    let max_z12 = z1.max(z2);

    let is_en_tier1 = layout == Layout::Us && min_z12 > 1.8 && max_z12 <= 3.90;
    let is_en_tier2 = layout == Layout::Us && max_z12 > 3.90 && min_z12 > 0.0 && min_z12 <= 2.35;
    let is_en_tier3 =
        layout == Layout::Us && max_z12 > 3.90 && max_z12 <= 4.30 && min_z12 > 2.35 && min_z12 <= 4.05;
    let is_en_tier4 = layout == Layout::Us
        && l1_len >= 2
        && l2_len >= 2
        && min_z12 > 2.35
        && min_z12 <= 3.30
        && max_z12 > 4.30
        && l1 != "inf";
    let is_en_tier5 = layout == Layout::Us
        && !is_cap1
        && l1_len == 1
        && l1 != "a"
        && l1 != "i"
        && l2_len >= 3
        && z2 > 2.35
        && z2 <= 3.10;

    let can_shift = min_z12 <= 1.8 || is_en_tier1 || is_en_tier2 || is_en_tier3 || is_en_tier4 || is_en_tier5;
    let has_ctx_shift = det.ctx(layout).is_some()
        && !prev_context_words.is_empty()
        && ((layout == Layout::Us
            && !(l1_len == 1 && is_cap1)
            && ((min_z12 <= 3.30 && max_z12 >= 4.5) || (min_z12 <= 2.0 && max_z12 >= 4.0)))
            || (layout == Layout::Il
                && l1_len == 1
                && l2_len >= 2
                && !w1.contains('\'')
                && !w1.contains('"')));

    let is_he_sofit_split = layout == Layout::Il
        && l1_len >= 2
        && l2_len == 1
        && is_he_sofit(l2_chars[0])
        && !is_he_sofit(*l1_chars.last().unwrap());

    if !can_shift && !has_ctx_shift && !is_he_sofit_split && min_z12 > 2.85 {
        return None;
    }
    if z1 == 0.0 && compound_zipf(det, &l1, layout) >= 3.5 {
        return None;
    }
    if z2 == 0.0 && compound_zipf(det, &l2, layout) >= 3.5 {
        return None;
    }

    let mut cands: Vec<(String, String)> = Vec::new();
    if can_shift {
        if l2_len >= 2 {
            let mut a = l1.clone();
            a.push(l2_chars[0]);
            let b: String = l2_chars[1..].iter().collect();
            cands.push((a, b));
        }
        if l1_len >= 2 {
            let a: String = l1_chars[..l1_len - 1].iter().collect();
            let mut b = String::new();
            b.push(*l1_chars.last().unwrap());
            b.push_str(&l2);
            cands.push((a, b));
        }
    }

    let lm1 = lm.mean_log_prob(&l1);
    let lm2 = lm.mean_log_prob(&l2);
    let base_lm = lm1 + lm2;
    if is_en_tier3 && lm1.max(lm2) > -2.65 {
        cands.clear();
    }
    if is_en_tier4 && lm1.min(lm2) > -2.55 {
        cands.clear();
    }
    if is_en_tier5 && lm2 > -2.85 {
        cands.clear();
    }

    let mut best: Option<(f32, String, String, f32, f32, f32)> = None;
    for (a, b) in cands {
        if !is_clean_script_token(&a, layout) || !is_clean_script_token(&b, layout) {
            continue;
        }
        let za = wf.zipf(&a);
        let zb = wf.zipf(&b);
        let a_len = a.chars().count();
        let b_len = b.chars().count();
        let dual_oov_en = layout == Layout::Us && z1 == 0.0 && z2 == 0.0;
        let mut min_req_a = if a_len == 1 {
            6.5
        } else if a_len == 2 {
            4.6
        } else {
            3.8
        };
        let mut min_req_b = if b_len == 1 {
            6.5
        } else if b_len == 2 {
            4.6
        } else {
            3.8
        };
        if dual_oov_en && za.max(zb) >= 5.5 {
            if a_len >= 5 {
                min_req_a = 3.3;
            }
            if b_len >= 5 {
                min_req_b = 3.3;
            }
        }
        if za < min_req_a || zb < min_req_b {
            continue;
        }
        let dz = (za + zb) - (z1 + z2);
        let dlm = (lm.mean_log_prob(&a) + lm.mean_log_prob(&b)) - base_lm;
        if dual_oov_en && za.min(zb) < 3.8 && (dz < 8.0 || dlm < 1.00) {
            continue;
        }
        if is_en_tier1 {
            if za.min(zb) < 5.7 || dz < 5.2 || dlm < 1.00 {
                continue;
            }
        } else if is_en_tier2 {
            let is_the_prefix_shift = !is_cap1
                && a == "the"
                && l1_len == 4
                && l1.starts_with("the")
                && z1 <= 2.0
                && l2_len >= 3
                && zb >= 4.5
                && (zb - z2) >= 0.4
                && dz >= 5.5
                && dlm >= 0.70;
            if !is_the_prefix_shift && (za.min(zb) < 6.4 || dz < 5.5 || dlm < 1.85) {
                continue;
            }
        } else if is_en_tier3 {
            if za.min(zb) < 6.4 || dz < 5.8 || dlm < 1.40 {
                continue;
            }
        } else if is_en_tier4 {
            if za.min(zb) < 6.8 || dz < 4.0 || dlm < 0.85 {
                continue;
            }
        } else if is_en_tier5 {
            if za < 6.4 || zb < 6.0 || dz < 4.5 || dlm < 1.80 {
                continue;
            }
        } else {
            if dz < 3.5 {
                continue;
            }
            if max_z12 >= 4.5 && min_z12 > 0.0 {
                continue;
            }
            if z1 >= 4.5 && za < z1 - 0.5 && za < 5.5 {
                continue;
            }
            if z2 >= 4.5 && zb < z2 - 0.5 && zb < 5.5 {
                continue;
            }
            if dlm < 0.25 {
                continue;
            }
        }
        let score = dz + dlm;
        if best.as_ref().map_or(true, |b_cur| score > b_cur.0) {
            best = Some((score, a, b, za, zb, dlm));
        }
    }

    // Compound 1-char space shift + single adjacent-swap in OOV second word ('wit hteh' -> 'with the')
    if best.is_none() && layout == Layout::Us && z2 == 0.0 && l2_len >= 4 && l1_len >= 2 {
        let mut a_sw = l1.clone();
        a_sw.push(l2_chars[0]);
        let b_raw: String = l2_chars[1..].iter().collect();
        if is_clean_script_token(&a_sw, Layout::Us) && !det.ignore_words.contains(&a_sw) {
            let za_sw = wf.zipf(&a_sw);
            if za_sw >= 5.5 && (za_sw - z1) >= 2.0 {
                if let Some(b_ks) = string_to_keystrokes(&b_raw, Layout::Us) {
                    if let Some(sub_b) = det.suggest_minor_typo(&b_ks, Layout::Us, &[]) {
                        let sub_b_z = wf.zipf(&sub_b.to_text);
                        if sub_b.kind == "swap"
                            && sub_b_z >= 6.5
                            && !det.ignore_words.contains(&sub_b.to_text)
                        {
                            let dlm_sw = (lm.mean_log_prob(&a_sw) + lm.mean_log_prob(&sub_b.to_text))
                                - base_lm;
                            if dlm_sw >= 1.0 {
                                let dz_sw = (za_sw + sub_b_z) - (z1 + z2);
                                best = Some((
                                    dz_sw + dlm_sw,
                                    a_sw,
                                    sub_b.to_text,
                                    za_sw,
                                    sub_b_z,
                                    dlm_sw,
                                ));
                            }
                        }
                    }
                }
            }
        }
    }

    // ContextGRU-LM space-shift fallback
    if best.is_none() && has_ctx_shift {
        if let Some(ctx_lm) = det.ctx(layout) {
            let ctx_prev_ss: Vec<String> = prev_context_words
                .iter()
                .filter_map(|w| {
                    let norm = if layout == Layout::Us {
                        w.to_lowercase()
                    } else {
                        w.clone()
                    };
                    if !norm.is_empty() && is_clean_script_token(&norm, layout) {
                        Some(norm)
                    } else {
                        None
                    }
                })
                .collect();
            let start = ctx_prev_ss.len().saturating_sub(4);
            let ctx_slice = &ctx_prev_ss[start..];
            if !ctx_slice.is_empty() {
                if let Some((a_ss, b_ss, _za_ss, _zb_ss, lp_ss, gain_ss)) =
                    resolve_space_shift(det, ctx_lm, layout, ctx_slice, &l1, &l2)
                {
                    if !det.ignore_words.contains(&a_ss) && !det.ignore_words.contains(&b_ss) {
                        let fixed1_ss = format!(
                            "{lead1}{}",
                            if is_cap1 { capitalize_first(&a_ss) } else { a_ss }
                        );
                        let fixed2_ss = format!("{b_ss}{trail2}");
                        if string_to_keystrokes(&fixed1_ss, layout).is_some()
                            && string_to_keystrokes(&fixed2_ss, layout).is_some()
                        {
                            return Some(TypoDecision {
                                layout,
                                from_text: format!("{w1} {w2}"),
                                to_text: format!("{fixed1_ss} {fixed2_ss}"),
                                kind: "space".to_string(),
                                reason: format!("typo:space(ctx, lp:{lp_ss:.1}, gain:{gain_ss:+.1})"),
                            });
                        }
                    }
                }
            }
        }
    }

    // Accidental extra space splitting a single common word ('a nother' -> 'another', 'שלו ם' -> 'שלום')
    let Some((_, a, b, za, zb, dlm)) = best else {
        let merged = format!("{l1}{l2}");
        let merged_len = merged.chars().count();
        if (merged_len >= 5 || (is_he_sofit_split && merged_len >= 3))
            && !det.ignore_words.contains(&merged)
            && is_clean_script_token(&merged, layout)
        {
            let zm = wf.zipf(&merged);
            let ok_merge = (min_z12 <= 2.40 && zm >= 4.8 && (l2_len >= 2 || z1 <= 2.0))
                || (layout == Layout::Us && l1 == "a" && z2 <= 2.70 && zm >= 4.8)
                || (layout == Layout::Us
                    && l1_len >= 2
                    && l2_len >= 2
                    && min_z12 <= 2.85
                    && zm >= 5.5
                    && (zm - min_z12) >= 2.8)
                || (layout == Layout::Us
                    && l1_len >= 4
                    && l2_len == 1
                    && !matches!(l2.as_str(), "a" | "e" | "i" | "o" | "u" | "x" | "y" | "z")
                    && z1 <= 1.8
                    && zm >= 4.0)
                || (is_he_sofit_split && zm >= 4.0 && lm.mean_log_prob(&merged) >= -3.0);
            if ok_merge {
                let fixed_m = format!(
                    "{lead1}{}{trail2}",
                    if is_cap1 { capitalize_first(&merged) } else { merged }
                );
                if string_to_keystrokes(&fixed_m, layout).is_some() {
                    return Some(TypoDecision {
                        layout,
                        from_text: format!("{w1} {w2}"),
                        to_text: fixed_m,
                        kind: "space".to_string(),
                        reason: format!("typo:space(merge, z:{z1:.1}+{z2:.1}->{zm:.1})"),
                    });
                }
            }
        }
        return None;
    };

    let fixed1 = format!("{lead1}{}", if is_cap1 { capitalize_first(&a) } else { a });
    let fixed2 = format!("{b}{trail2}");
    if string_to_keystrokes(&fixed1, layout).is_none() || string_to_keystrokes(&fixed2, layout).is_none() {
        return None;
    }

    Some(TypoDecision {
        layout,
        from_text: format!("{w1} {w2}"),
        to_text: format!("{fixed1} {fixed2}"),
        kind: "space".to_string(),
        reason: format!("typo:space(z:{z1:.1}+{z2:.1}->{za:.1}+{zb:.1}, Δlm:{dlm:+.2})"),
    })
}

// ============================================================================
// Public Entrypoint 3: Contextual Typo Disambiguation
// ============================================================================

/// Disambiguate a genuinely ambiguous or real-word typo using its immediate neighbor word
/// and `ContextGRULM`.
///
/// Returns `Some((TypoDecision, replaces_prev_word))`:
/// - Lookbehind (`replaces_prev_word = false`): `prev_keys` clarifies `cur_keys` immediately
///   (e.g. `i thnk` -> `think`, `זה מבאמת` -> `זה באמת`, `humans shoud` -> `humans should`).
/// - Lookahead (`replaces_prev_word = true`): `cur_keys` clarifies `prev_keys` after the fact
///   (e.g. `thnk you` -> `thank you`, `where ware you` -> `where are you`, `sory i` -> `sorry i`).
pub fn suggest_context_typo(
    det: &LanguageDetector,
    prev_keys: &[KeyStroke],
    cur_keys: &[KeyStroke],
    layout: Layout,
    prev_context_words: &[String],
    prev_mash_pairs: &[(usize, usize)],
) -> Option<(TypoDecision, bool)> {
    if !(1..=24).contains(&prev_keys.len()) || !(1..=24).contains(&cur_keys.len()) {
        return None;
    }

    let w1 = render_keystrokes(prev_keys, layout);
    let w2 = render_keystrokes(cur_keys, layout);
    if w1.is_empty() || w2.is_empty() {
        return None;
    }
    let w1_num = layout == Layout::Us
        && w1.is_ascii()
        && w1.chars().all(|c| c.is_ascii_digit())
        && (1..=4).contains(&w1.len());
    if (!w1_num && has_non_prose_char(&w1)) || has_non_prose_char(&w2) {
        return None;
    }

    let (c1_start, c1_end) = strip_outer_punct_bounds(&w1, layout);
    let (c2_start, c2_end) = strip_outer_punct_bounds(&w2, layout);
    let c1 = &w1[c1_start..c1_end];
    let c2 = &w2[c2_start..c2_end];
    if c1.is_empty() || c2.is_empty() {
        return None;
    }
    let l1 = if layout == Layout::Us {
        c1.to_lowercase()
    } else {
        c1.to_string()
    };
    let l2 = if layout == Layout::Us {
        c2.to_lowercase()
    } else {
        c2.to_string()
    };
    let wf = det.wf(layout);

    // ------------------------------------------------------------------------
    // Hebrew Contextual Disambiguation
    // ------------------------------------------------------------------------
    if layout == Layout::Il {
        // 1) Curated Hebrew lookbehind ('אני ראוה' -> 'אני רואה')
        if !det.ignore_words.contains(&w2)
            && !det.ignore_words.contains(&l2)
            && !ends_with_clause_punct(&w1)
        {
            if let Some(replacement) = he_ctx_after_prev(&l2, &l1) {
                let fixed_w2 = format!("{}{replacement}{}", &w2[..c2_start], &w2[c2_end..]);
                if fixed_w2 != w2 && string_to_keystrokes(&fixed_w2, layout).is_some() {
                    let tz = wf.zipf(replacement);
                    return Some((
                        TypoDecision {
                            layout,
                            from_text: w2,
                            to_text: fixed_w2,
                            kind: "ctx".to_string(),
                            reason: format!("typo:ctx(after:{l1}, z:{tz:.1})"),
                        },
                        false,
                    ));
                }
            }
        }

        // 2) Hebrew lookahead: 'במאת <next>' -> 'באמת <next>'
        if l1 == "במאת"
            && !det.ignore_words.contains(&w1)
            && !det.ignore_words.contains(&l1)
            && !HE_BEMEAT_COMPLEMENT_WORDS.contains(&l2.as_str())
            && !l2.ends_with("ים")
            && !l2.ends_with("ות")
            && !w2.chars().any(|ch| ch.is_ascii_digit() || ch == '-' || ch == '"')
            && is_clean_script_token(&l2, Layout::Il)
            && wf.zipf(&l2) >= 3.5
        {
            let fixed_w1 = format!("{}באמת{}", &w1[..c1_start], &w1[c1_end..]);
            if fixed_w1 != w1 && string_to_keystrokes(&fixed_w1, layout).is_some() {
                let tz = wf.zipf("באמת");
                return Some((
                    TypoDecision {
                        layout,
                        from_text: format!("{w1} {w2}"),
                        to_text: format!("{fixed_w1} {w2}"),
                        kind: "ctx".to_string(),
                        reason: format!("typo:ctx(before:{l2}, z:{tz:.1})"),
                    },
                    true,
                ));
            }
        }

        // 3) Pillar 2 (Mode A): Generalized Neural ContextGRU-LM OOV/web-noise disambiguation (HE)
        if let Some(ctx_he) = det.ctx(Layout::Il) {
            if l2.chars().count() >= 4
                && !ends_with_clause_punct(&w1)
                && is_clean_script_token(&l1, Layout::Il)
                && is_clean_script_token(&l2, Layout::Il)
                && !det.ignore_words.contains(&w2)
                && !det.ignore_words.contains(&l2)
            {
                let is_pref_he = is_common_prefix(det, Layout::Il, &l2);
                let us_alt = render_keystrokes(cur_keys, Layout::Us);
                let us_core = strip_outer_punct(&us_alt, Layout::Us).to_lowercase();
                let other_z_he = if us_core.is_empty() {
                    0.0
                } else {
                    det.wf(Layout::Us).zipf(&us_core)
                };
                let mut ctx_prev_he: Vec<String> = prev_context_words
                    .iter()
                    .filter(|w| !w.is_empty() && is_clean_script_token(w, Layout::Il))
                    .cloned()
                    .collect();
                let start = ctx_prev_he.len().saturating_sub(3);
                ctx_prev_he = ctx_prev_he[start..].to_vec();
                ctx_prev_he.push(l1.clone());

                if let Some(he_ctx) =
                    resolve_oov(det, ctx_he, Layout::Il, &ctx_prev_he, &l2, is_pref_he, other_z_he)
                {
                    if he_ctx.target != l2 && !det.ignore_words.contains(&he_ctx.target) {
                        let fixed_w2 = format!("{}{}{}", &w2[..c2_start], he_ctx.target, &w2[c2_end..]);
                        if fixed_w2 != w2 && string_to_keystrokes(&fixed_w2, layout).is_some() {
                            return Some((
                                TypoDecision {
                                    layout,
                                    from_text: w2,
                                    to_text: fixed_w2,
                                    kind: "ctx".to_string(),
                                    reason: format!(
                                        "typo:ctx(neural-oov, lp:{:.1}, gain:{:+.1}, m:{:+.1})",
                                        he_ctx.ctx_lp, he_ctx.ctx_gain, he_ctx.margin
                                    ),
                                },
                                false,
                            ));
                        }
                    }
                }
            }
        }

        // 4) Trigram real-word fallback for Hebrew
        if let Some(tri) = suggest_trigram_context_typo(det, prev_keys, cur_keys, layout, prev_context_words) {
            return Some((tri, true));
        }

        return None;
    }

    // ------------------------------------------------------------------------
    // English Contextual Disambiguation
    // ------------------------------------------------------------------------

    // 1a) Singular determiner + rolled-over possessive 'Xs'' -> "X's"
    if matches!(
        l1.as_str(),
        "this" | "a" | "an" | "each" | "every" | "one" | "another"
    ) && w2.matches('\'').count() == 1
        && w2.ends_with("s'")
        && c2.len() >= 4
        && c2.ends_with('s')
        && c2.is_ascii()
        && c2.chars().all(|c| c.is_ascii_alphabetic())
        && (py_islower(c2) || is_title_case(c2))
        && !det.ignore_words.contains(&w2.to_lowercase())
    {
        let base_s = c2.to_lowercase();
        let base = &base_s[..base_s.len() - 1];
        if !base_s.ends_with("ss")
            && !base_s.ends_with("us")
            && !base_s.ends_with("is")
            && !base_s.ends_with("os")
            && !base_s.ends_with("as")
            && !base.ends_with('s')
            && !base.ends_with('x')
            && !base.ends_with('z')
            && !base.ends_with("ch")
            && !base.ends_with("sh")
            && wf.zipf(base) >= 3.8
        {
            let apos_s = format!("{base}'s");
            let tz_ap = wf.zipf(&apos_s);
            if tz_ap >= 2.0 {
                let fixed_ap = if is_title_case(c2) {
                    capitalize_first(&apos_s)
                } else {
                    apos_s
                };
                let fixed_w2 = format!("{}{fixed_ap}", &w2[..c2_start]);
                if fixed_w2 != w2 && string_to_keystrokes(&fixed_w2, layout).is_some() {
                    return Some((
                        TypoDecision {
                            layout,
                            from_text: w2,
                            to_text: fixed_w2,
                            kind: "ctx".to_string(),
                            reason: format!("typo:ctx(singular-poss:{l1}, z:{tz_ap:.1})"),
                        },
                        false,
                    ));
                }
            }
        }
    }

    // 1b) Double comma-for-dot Latin abbreviation typo ('e,g,' -> 'e.g.', 'i,e,' -> 'i.e.')
    if !py_isupper(&w2)
        && (l2 == "e,g" || l2 == "i,e")
        && (py_islower(c2) || is_title_case(c2))
        && !det.ignore_words.contains(&w2.to_lowercase())
    {
        let lead2_la = &w2[..c2_start];
        let trail2_la = &w2[c2_end..];
        if (lead2_la.is_empty() || lead2_la == "(")
            && trail2_la == ","
            && (w1.ends_with(',') || w1.ends_with(';') || w1.ends_with(':') || lead2_la == "(")
            && l1.len() >= 3
            && !EN_LATIN_ABBR_CODE_PREV.contains(&l1.as_str())
            && !w1
                .chars()
                .any(|ch| "([{}])=_/\\<>@#$%^&*+~`".contains(ch) || ch.is_ascii_digit())
            && is_clean_script_token(&l1, Layout::Us)
            && wf.zipf(&l1) >= 2.2
        {
            let base_la = if l2 == "e,g" { "e.g" } else { "i.e" };
            let fixed_la = if c2.chars().next().map_or(false, |c| c.is_uppercase()) {
                capitalize_first(base_la)
            } else {
                base_la.to_string()
            };
            let fixed_w2 = format!("{lead2_la}{fixed_la}.");
            if fixed_w2 != w2 && string_to_keystrokes(&fixed_w2, layout).is_some() {
                return Some((
                    TypoDecision {
                        layout,
                        from_text: w2,
                        to_text: fixed_w2,
                        kind: "ctx".to_string(),
                        reason: format!("typo:ctx(latin-abbr-comma, after:{l1})"),
                    },
                    false,
                ));
            }
        }
    }

    // 1c) Adjacent-key 'w.g.' -> 'e.g.' after prose punctuation or '('
    if c2 == "w.g" && !det.ignore_words.contains(&w2.to_lowercase()) {
        let lead2_wg = &w2[..c2_start];
        let trail2_wg = &w2[c2_end..];
        if (lead2_wg.is_empty() || lead2_wg == "(")
            && (trail2_wg == "." || trail2_wg == ".,")
            && (w1.ends_with(',') || w1.ends_with(';') || w1.ends_with(':') || lead2_wg == "(")
            && l1.len() >= 3
            && !EN_LATIN_ABBR_CODE_PREV.contains(&l1.as_str())
            && !w1
                .chars()
                .any(|ch| "([{}])=_/\\<>@#$%^&*+~`.".contains(ch) || ch.is_ascii_digit())
            && is_clean_script_token(&l1, Layout::Us)
            && wf.zipf(&l1) >= 2.2
        {
            let fixed_w2 = format!("{lead2_wg}e.g{trail2_wg}");
            if fixed_w2 != w2 && string_to_keystrokes(&fixed_w2, layout).is_some() {
                return Some((
                    TypoDecision {
                        layout,
                        from_text: w2,
                        to_text: fixed_w2,
                        kind: "ctx".to_string(),
                        reason: format!("typo:ctx(latin-abbr-wg, after:{l1})"),
                    },
                    false,
                ));
            }
        }
    }

    // 1d) Curated EN lookbehind table (_EN_CTX_AFTER_PREV)
    const LOWER_ONLY_AFTER: &[&str] = &[
        "yu", "ou", "se", "tis", "tst", "bne", "iu", "oto", "loko", "fromp", "ata", "fomr",
        "egenerate", "vwindow", "fater", "fromally", "odnnt", "emila", "repots", "thianks",
        "shoipping", "nelines", "coed", "ware", "textent", "godo",
    ];
    if !det.ignore_words.contains(&w2.to_lowercase())
        && !det.ignore_words.contains(&l2)
        && (!LOWER_ONLY_AFTER.contains(&l2.as_str()) || py_islower(c2))
        && (!matches!(l2.as_str(), "ware" | "emila") || !ends_with_clause_punct(&w1))
        && (py_islower(c2) || is_title_case(c2))
    {
        if let Some(replacement) = en_ctx_after_prev(&l2, &l1) {
            let fixed_c2 = if is_title_case(c2) {
                capitalize_first(replacement)
            } else {
                replacement.to_string()
            };
            let fixed_w2 = format!("{}{fixed_c2}{}", &w2[..c2_start], &w2[c2_end..]);
            if fixed_w2 != w2 && can_type_phrase(&fixed_w2, layout) {
                let tz = wf.zipf(replacement);
                return Some((
                    TypoDecision {
                        layout,
                        from_text: w2,
                        to_text: fixed_w2,
                        kind: "ctx".to_string(),
                        reason: format!("typo:ctx(after:{l1}, z:{tz:.1})"),
                    },
                    false,
                ));
            }
        }
    }

    // 2) Curated EN lookahead table (_EN_CTX_BEFORE_NEXT)
    const LOWER_ONLY_BEFORE: &[&str] = &[
        "amd", "yu", "ou", "se", "bne", "iu", "oto", "hwo", "muc", "coed",
    ];
    if !det.ignore_words.contains(&w1.to_lowercase())
        && !det.ignore_words.contains(&l1)
        && !py_isupper(&w1)
        && !is_camel_case(&w1)
        && (!LOWER_ONLY_BEFORE.contains(&l1.as_str()) || py_islower(c1))
        && (py_islower(c1) || is_title_case(c1))
        && !ends_with_sentence_punct(&w1)
    {
        if let Some(replacement) = en_ctx_before_next(&l1, &l2) {
            let fixed_c1 = if is_title_case(c1) {
                capitalize_first(replacement)
            } else {
                replacement.to_string()
            };
            let fixed_w1 = format!("{}{fixed_c1}{}", &w1[..c1_start], &w1[c1_end..]);
            if fixed_w1 != w1 && string_to_keystrokes(&fixed_w1, layout).is_some() {
                let tz = wf.zipf(replacement);
                return Some((
                    TypoDecision {
                        layout,
                        from_text: format!("{w1} {w2}"),
                        to_text: format!("{fixed_w1} {w2}"),
                        kind: "ctx".to_string(),
                        reason: format!("typo:ctx(before:{l2}, z:{tz:.1})"),
                    },
                    true,
                ));
            }
        }
    }

    // 3) Pillar 2 (Mode D): Hardware-confirmed 2-char trailing adjacent-key graze lookahead
    if let Some(ctx_en) = det.ctx(Layout::Us) {
        if prev_keys.len() == 2
            && prev_mash_pairs.contains(&(0, 1))
            && w1 == c1
            && py_islower(c1)
            && l1.len() == 2
            && py_islower(c2)
            && w2.starts_with(c2)
            && !w2.contains('"')
            && is_clean_script_token(&l1, Layout::Us)
            && is_clean_script_token(&l2, Layout::Us)
            && !det.ignore_words.contains(&w1)
            && !det.ignore_words.contains(&w1[..1])
            && !det.ignore_words.contains(&w2.to_lowercase())
            && !det.ignore_words.contains(&l2)
        {
            let ctx_prev_sg = clean_en_prev(prev_context_words, 3);
            if let Some(sg_ctx) = resolve_short_graze_lookahead(det, ctx_en, &ctx_prev_sg, &l1, &l2)
            {
                if sg_ctx.target != l1
                    && !det.ignore_words.contains(&sg_ctx.target)
                    && string_to_keystrokes(&sg_ctx.target, layout).is_some()
                {
                    return Some((
                        TypoDecision {
                            layout,
                            from_text: format!("{w1} {w2}"),
                            to_text: format!("{} {w2}", sg_ctx.target),
                            kind: "ctx".to_string(),
                            reason: format!(
                                "typo:ctx(short-graze, lp:{:.1}, gain:{:+.1})",
                                sg_ctx.ctx_lp, sg_ctx.ctx_gain
                            ),
                        },
                        true,
                    ));
                }
            }
        }

        // 4) Pillar 2 (Mode A): Generalized Neural ContextGRU-LM OOV disambiguation (EN)
        let prev_has_clean_en = prev_context_words
            .iter()
            .any(|w| !w.is_empty() && is_clean_script_token(&w.to_lowercase(), Layout::Us));
        if py_islower(c2)
            && l2.len() >= 4
            && !ends_with_clause_punct(&w1)
            && (is_clean_script_token(&l1, Layout::Us) || (w1_num && prev_has_clean_en))
            && is_clean_script_token(&l2, Layout::Us)
            && !det.ignore_words.contains(&w2.to_lowercase())
            && !det.ignore_words.contains(&l2)
        {
            let is_pref_en = is_common_prefix(det, Layout::Us, &l2);
            let il_alt = render_keystrokes(cur_keys, Layout::Il);
            let il_core = strip_outer_punct(&il_alt, Layout::Il);
            let other_z_en = if il_core.is_empty() {
                0.0
            } else {
                det.wf(Layout::Il).zipf(il_core)
            };
            let mut ctx_prev_en = clean_en_prev(prev_context_words, 3);
            ctx_prev_en.push(l1.clone());

            if let Some(en_ctx) =
                resolve_oov(det, ctx_en, Layout::Us, &ctx_prev_en, &l2, is_pref_en, other_z_en)
            {
                if en_ctx.target != l2 && !det.ignore_words.contains(&en_ctx.target) {
                    let fixed_w2 = format!("{}{}{}", &w2[..c2_start], en_ctx.target, &w2[c2_end..]);
                    if fixed_w2 != w2 && string_to_keystrokes(&fixed_w2, layout).is_some() {
                        return Some((
                            TypoDecision {
                                layout,
                                from_text: w2,
                                to_text: fixed_w2,
                                kind: "ctx".to_string(),
                                reason: format!(
                                    "typo:ctx(neural-oov, lp:{:.1}, gain:{:+.1}, m:{:+.1})",
                                    en_ctx.ctx_lp, en_ctx.ctx_gain, en_ctx.margin
                                ),
                            },
                            false,
                        ));
                    }
                }
            }

            // Leading anticipatory-echo insertion on OOV past-tense '-ed' verbs ('we sfinished' -> 'we finished')
            let trail2 = &w2[c2_end..];
            if l2.len() >= 7
                && l2.ends_with("ed")
                && c2_start == 0
                && matches!(trail2, "" | "." | "," | "!" | "?" | ";" | ":")
                && wf.zipf(&l2) == 0.0
                && !is_pref_en
                && other_z_en < 2.0
                && EN_LEAD_ECHO_ED_PREV.contains(&l1.as_str())
            {
                let le_cand = &l2[1..];
                let le_zt = wf.zipf(le_cand);
                if le_zt >= 4.0
                    && l2.as_bytes()[0] != le_cand.as_bytes()[0]
                    && le_cand[1..].as_bytes().contains(&l2.as_bytes()[0])
                    && !det.ignore_words.contains(le_cand)
                {
                    let mut has_rival_le = false;
                    for ri in 1..l2.len() {
                        let rc = format!("{}{}", &l2[..ri], &l2[ri + 1..]);
                        if rc != le_cand && wf.zipf(&rc) >= le_zt - 1.0 {
                            has_rival_le = true;
                            break;
                        }
                    }
                    if !has_rival_le {
                        let lm_lp_le = ctx_en.score_candidates(&ctx_prev_en, &[le_cand.to_string()], &[])[0];
                        if lm_lp_le >= -14.0 {
                            let fixed_w2 = format!("{le_cand}{trail2}");
                            if fixed_w2 != w2 && string_to_keystrokes(&fixed_w2, layout).is_some() {
                                return Some((
                                    TypoDecision {
                                        layout,
                                        from_text: w2,
                                        to_text: fixed_w2,
                                        kind: "ctx".to_string(),
                                        reason: format!(
                                            "typo:ctx(lead-echo-ed, z:{le_zt:.1}, lp:{lm_lp_le:.1})"
                                        ),
                                    },
                                    false,
                                ));
                            }
                        }
                    }
                }
            }
        }

        // 5) Pillar 2 (Mode B2): 4-char lowercase EN web-noise doubled-letter omission with right context
        if py_islower(c1)
            && py_islower(c2)
            && w1 == c1
            && w2.starts_with(c2)
            && l1.len() == 4
            && is_clean_script_token(&l1, Layout::Us)
            && is_clean_script_token(&l2, Layout::Us)
            && !det.ignore_words.contains(&w1)
            && !det.ignore_words.contains(&w2.to_lowercase())
            && !det.ignore_words.contains(&l2)
        {
            let ctx_prev_do = clean_en_prev(prev_context_words, 3);
            if let Some(do_res) =
                resolve_double_letter_omit_with_right_context(det, ctx_en, &ctx_prev_do, &l1, &l2)
            {
                if do_res.target != l1
                    && !det.ignore_words.contains(&do_res.target)
                    && string_to_keystrokes(&do_res.target, layout).is_some()
                {
                    return Some((
                        TypoDecision {
                            layout,
                            from_text: format!("{w1} {w2}"),
                            to_text: format!("{} {w2}", do_res.target),
                            kind: "ctx".to_string(),
                            reason: format!(
                                "typo:ctx(dbl-omit, lp:{:.1}, gain:{:+.1}, m:{:+.1})",
                                do_res.ctx_lp, do_res.ctx_gain, do_res.margin
                            ),
                        },
                        true,
                    ));
                }
            }
        }

        // 6) Pillar 2 (Mode B3): 3-char lowercase EN web-attested adjacent-swap with right context
        let last_prev_clean_en = prev_context_words.is_empty()
            || prev_context_words
                .last()
                .map_or(false, |w| !w.is_empty() && is_clean_script_token(&w.to_lowercase(), Layout::Us));
        if py_islower(c1)
            && py_islower(c2)
            && w1 == c1
            && w2.starts_with(c2)
            && l1.len() == 3
            && is_clean_script_token(&l1, Layout::Us)
            && is_clean_script_token(&l2, Layout::Us)
            && !det.ignore_words.contains(&w1)
            && !det.ignore_words.contains(&w2.to_lowercase())
            && !det.ignore_words.contains(&l2)
            && last_prev_clean_en
        {
            let ctx_prev_sw3 = clean_en_prev(prev_context_words, 3);
            if let Some(sw3_res) =
                resolve_short_swap_with_right_context(det, ctx_en, &ctx_prev_sw3, &l1, &l2)
            {
                if sw3_res.target != l1
                    && !det.ignore_words.contains(&sw3_res.target)
                    && string_to_keystrokes(&sw3_res.target, layout).is_some()
                {
                    return Some((
                        TypoDecision {
                            layout,
                            from_text: format!("{w1} {w2}"),
                            to_text: format!("{} {w2}", sw3_res.target),
                            kind: "ctx".to_string(),
                            reason: format!(
                                "typo:ctx(short-swap, lp:{:.1}, gain:{:+.1}, m:{:+.1})",
                                sw3_res.ctx_lp, sw3_res.ctx_gain, sw3_res.margin
                            ),
                        },
                        true,
                    ));
                }
            }
        }

        // 7) Pillar 2 (Mode B5): 2-char lowercase EN adjacent-swap with right context
        if py_islower(c1)
            && py_islower(c2)
            && w1 == c1
            && w2.starts_with(c2)
            && l1.len() == 2
            && is_clean_script_token(&l1, Layout::Us)
            && is_clean_script_token(&l2, Layout::Us)
            && !det.ignore_words.contains(&w1)
            && !det.ignore_words.contains(&w2.to_lowercase())
            && !det.ignore_words.contains(&l2)
            && last_prev_clean_en
        {
            let ctx_prev_sw2 = clean_en_prev(prev_context_words, 3);
            if let Some(sw2_res) =
                resolve_short_swap2_with_right_context(det, ctx_en, &ctx_prev_sw2, &l1, &l2)
            {
                if sw2_res.target != l1
                    && !det.ignore_words.contains(&sw2_res.target)
                    && string_to_keystrokes(&sw2_res.target, layout).is_some()
                {
                    return Some((
                        TypoDecision {
                            layout,
                            from_text: format!("{w1} {w2}"),
                            to_text: format!("{} {w2}", sw2_res.target),
                            kind: "ctx".to_string(),
                            reason: format!(
                                "typo:ctx(short-swap2, lp:{:.1}, gain:{:+.1}, m:{:+.1})",
                                sw2_res.ctx_lp, sw2_res.ctx_gain, sw2_res.margin
                            ),
                        },
                        true,
                    ));
                }
            }
        }
    }

    // 8) Real-word trigram fallback ('where ware you' -> 'where are you', 'link top it' -> 'link to it')
    if let Some(tri) = suggest_trigram_context_typo(det, prev_keys, cur_keys, layout, prev_context_words) {
        return Some((tri, true));
    }

    None
}

// ============================================================================
// Public Entrypoint 4: Trigram Real-Word Contextual Disambiguation
// ============================================================================

/// Resolve real-word contextual slips on `prev_keys` using both left (`prev_context_words`)
/// and right (`cur_keys`) context via `ContextGRULM`
/// (e.g. `where ware you` -> `where are you`, `link top it` -> `link to it`,
/// `a lot fo people` -> `a lot of people`, `הוא במאת לא` -> `הוא באמת לא`).
pub fn suggest_trigram_context_typo(
    det: &LanguageDetector,
    prev_keys: &[KeyStroke],
    cur_keys: &[KeyStroke],
    layout: Layout,
    prev_context_words: &[String],
) -> Option<TypoDecision> {
    let ctx_lm = det.ctx(layout)?;
    if prev_context_words.is_empty()
        || !(1..=24).contains(&prev_keys.len())
        || !(1..=24).contains(&cur_keys.len())
    {
        return None;
    }

    let w1 = render_keystrokes(prev_keys, layout);
    let w2 = render_keystrokes(cur_keys, layout);
    if w1.is_empty() || w2.is_empty() || has_non_prose_char(&w1) || has_non_prose_char(&w2) {
        return None;
    }

    let (c1_start, c1_end) = strip_outer_punct_bounds(&w1, layout);
    let (c2_start, c2_end) = strip_outer_punct_bounds(&w2, layout);
    let c1 = &w1[c1_start..c1_end];
    let c2 = &w2[c2_start..c2_end];
    if c1.is_empty() || c2.is_empty() || w1 != c1 || !w2.starts_with(c2) {
        return None;
    }

    let l1 = if layout == Layout::Us {
        if !py_islower(c1) || !py_islower(c2) {
            return None;
        }
        c1.to_lowercase()
    } else {
        c1.to_string()
    };
    let l2 = if layout == Layout::Us {
        c2.to_lowercase()
    } else {
        c2.to_string()
    };

    if !is_clean_script_token(&l1, layout)
        || !is_clean_script_token(&l2, layout)
        || det.ignore_words.contains(&l1)
        || det.ignore_words.contains(&l2)
    {
        return None;
    }

    let ctx_prev: Vec<String> = if layout == Layout::Us {
        clean_en_prev(prev_context_words, 4)
    } else {
        let v: Vec<String> = prev_context_words
            .iter()
            .filter(|w| !w.is_empty() && is_clean_script_token(w, Layout::Il))
            .cloned()
            .collect();
        let start = v.len().saturating_sub(4);
        v[start..].to_vec()
    };
    if ctx_prev.is_empty() {
        return None;
    }

    let tri = resolve_trigram(det, ctx_lm, layout, &ctx_prev, &l1, &l2)?;
    if tri.target == l1 || det.ignore_words.contains(&tri.target) {
        return None;
    }
    if string_to_keystrokes(&tri.target, layout).is_none() {
        return None;
    }

    Some(TypoDecision {
        layout,
        from_text: format!("{w1} {w2}"),
        to_text: format!("{} {w2}", tri.target),
        kind: "ctx".to_string(),
        reason: format!(
            "typo:ctx(trigram, lp:{:.1}, gain:{:+.1}, m:{:+.1})",
            tri.ctx_lp, tri.ctx_gain, tri.margin
        ),
    })
}

fn clean_en_prev(prev_context_words: &[String], max_keep: usize) -> Vec<String> {
    let cleaned: Vec<String> = prev_context_words
        .iter()
        .filter_map(|w| {
            let low = w.to_lowercase();
            if !low.is_empty() && is_clean_script_token(&low, Layout::Us) {
                Some(low)
            } else {
                None
            }
        })
        .collect();
    let start = cleaned.len().saturating_sub(max_keep);
    cleaned[start..].to_vec()
}
