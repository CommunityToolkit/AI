"""Writes UnicodeTables.g.cs: the character data of Hugging Face tokenizers, asked of tokenizers itself.

tokenizers takes its character data from several Rust crates, each with its own version of Unicode, and none of them
is the version of .NET, which also differs between .NET Framework, .NET and the invariant globalization mode. So the
reranker reads the character data of tokenizers from the tables of UnicodeTables.g.cs, which this script writes after
asking tokenizers, character by character, what each normalizer and pre-tokenizer does.

Some data shows only through its effect on more than one character, and is read from Python and checked against
tokenizers:

- the canonical combining classes, from unicodedata, checked by reordering each mark around one mark of each class;
- the pairs that compose, from the decompositions of unicodedata, checked with NFC;
- the grapheme cluster properties, from the regex module, checked with Precompiled normalizers built by sentencepiece.
  The regex module can know a newer Unicode than tokenizers: where tokenizers does otherwise, its answer wins.

Then the script checks its tables against tokenizers: the normal forms of each code point and the graphemes of random
texts must come out the same. It fails, instead of writing the file, at the first difference.

Run it with the versions of the header of UnicodeTables.g.cs:

    pip install tokenizers==0.23.3 sentencepiece==0.2.3 regex==2026.12.19
    python UnicodeTables.py UnicodeTables.g.cs
"""

import random
import sys
import unicodedata

import regex
import sentencepiece
import tokenizers
from tokenizers import AddedToken, Tokenizer, models, normalizers, pre_tokenizers

CODE_POINTS = [cp for cp in range(0x110000) if not 0xD800 <= cp <= 0xDFFF]
HANGUL = range(0xAC00, 0xD7A4)


def fail(message):
    raise SystemExit(f"UnicodeTables.py: {message}")


def hexes(text):
    return " ".join(f"U+{ord(c):04X}" for c in text)


# ---------------------------------------------------------------------------------------------------------------------
# The properties that tokenizers shows one character at a time
# ---------------------------------------------------------------------------------------------------------------------

PROPERTIES = [
    ("BertControl", "clean_text of BertNormalizer removes it."),
    ("BertWhiteSpace", "clean_text of BertNormalizer makes it a space."),
    ("Chinese", "handle_chinese_chars of BertNormalizer puts a space on each side of it."),
    ("WhiteSpace", "White space for the pre-tokenizers, the Strip normalizer and the lstrip and rstrip of added tokens."),
    ("Punctuation", "The BertPreTokenizer makes it a word of its own."),
    ("NonSpacingMark", "strip_accents of BertNormalizer removes it, after the canonical decomposition."),
    ("CombiningMark", "The StripAccents normalizer removes it."),
    ("WordCharacter", "A word character for the boundaries of single_word added tokens."),
    ("Letter", "A letter for the ByteLevel pre-tokenizer."),
    ("Number", "A number for the ByteLevel pre-tokenizer."),
]


def ask_properties():
    """The properties of each code point, as flags, and the lower case of each one that has one."""
    clean = normalizers.BertNormalizer(clean_text=True, handle_chinese_chars=False, strip_accents=False, lowercase=False)
    chinese = normalizers.BertNormalizer(clean_text=False, handle_chinese_chars=True, strip_accents=False, lowercase=False)
    bert_strip = normalizers.BertNormalizer(clean_text=False, handle_chinese_chars=False, strip_accents=True, lowercase=False)
    strip_accents = normalizers.StripAccents()
    strip = normalizers.Strip(left=True, right=True)
    lowercase = normalizers.Lowercase()
    whitespace_split = pre_tokenizers.WhitespaceSplit()
    bert_words = pre_tokenizers.BertPreTokenizer()
    byte_level = pre_tokenizers.ByteLevel(add_prefix_space=False, use_regex=True)

    # "x" is matched only between word boundaries; "a" around "x" keeps its id only when the white space goes.
    single_word = Tokenizer(models.WordLevel({"[UNK]": 0}, unk_token="[UNK]"))
    single_word.add_tokens([AddedToken("x", single_word=True, normalized=False)])
    stripping = Tokenizer(models.WordLevel({"[UNK]": 0, "a": 1}, unk_token="[UNK]"))
    stripping.add_tokens([AddedToken("x", lstrip=True, rstrip=True, normalized=False)])

    flags = {}
    lower = {}
    for cp in CODE_POINTS:
        c = chr(cp)
        found = set()

        cleaned = clean.normalize_str(f"a{c}b")
        if cleaned == "ab":
            found.add("BertControl")
        elif cleaned == "a b":
            found.add("BertWhiteSpace")
        elif cleaned != f"a{c}b":
            fail(f"clean_text gives {hexes(cleaned)} for {hexes(c)}")

        spaced = chinese.normalize_str(f"a{c}b")
        if spaced == f"a {c} b":
            found.add("Chinese")
        elif spaced != f"a{c}b":
            fail(f"handle_chinese_chars gives {hexes(spaced)} for {hexes(c)}")

        # The same white space everywhere: in WhitespaceSplit, Strip, the lstrip and rstrip of added tokens, the
        # BertPreTokenizer, and the \s of the regular expression of ByteLevel.
        white = [
            len(whitespace_split.pre_tokenize_str(f"a{c}b")) == 2,
            strip.normalize_str(f"{c}a{c}") == "a",
            stripping.encode(f"a{c}x{c}a", add_special_tokens=False).ids == [1, 2, 1],
            len(bert_words.pre_tokenize_str(f"a{c}b")) == 2,
        ]
        byte_level_words = [len(byte_level.pre_tokenize_str(f"{before}{c}")) == 1 for before in "a1!"]
        white.append(not any(byte_level_words))
        if all(white):
            found.add("WhiteSpace")
        elif any(white):
            fail(f"white space differs between the parts of tokenizers for {hexes(c)}: {white}")

        words = len(bert_words.pre_tokenize_str(f"a{c}b"))
        if words == 3:
            found.add("Punctuation")
        elif words not in (1, 2):
            fail(f"the BertPreTokenizer makes {words} words of a{hexes(c)}b")

        if bert_strip.normalize_str(f"a{c}b") == "ab":
            found.add("NonSpacingMark")

        stripped = strip_accents.normalize_str(f"a{c}b")
        if stripped == "ab":
            found.add("CombiningMark")
        elif stripped != f"a{c}b":
            fail(f"StripAccents gives {hexes(stripped)} for {hexes(c)}")

        left = single_word.encode(f"{c}x", add_special_tokens=False).ids == [0]
        right = single_word.encode(f"x{c}", add_special_tokens=False).ids == [0]
        if left != right:
            fail(f"single_word sees {hexes(c)} differently before and after the token")
        if left:
            found.add("WordCharacter")

        if byte_level_words[0]:
            found.add("Letter")
        if byte_level_words[1]:
            found.add("Number")
        if sum(byte_level_words) > 1:
            fail(f"ByteLevel puts {hexes(c)} in more than one class")

        flags[cp] = sum(1 << i for i, (name, _) in enumerate(PROPERTIES) if name in found)

        lowered = lowercase.normalize_str(c)
        if lowered != c:
            lower[cp] = lowered

    # Surrogates never reach tokenizers, which reads UTF-8: a lone one in a .NET string goes as the other code points
    # of its category, Cs, go in clean_text.
    for cp in range(0xD800, 0xE000):
        flags[cp] = 1 << 0
    return flags, lower


# ---------------------------------------------------------------------------------------------------------------------
# Normal forms
# ---------------------------------------------------------------------------------------------------------------------

NFD, NFKD, NFC, NFKC = normalizers.NFD(), normalizers.NFKD(), normalizers.NFC(), normalizers.NFKC()


def hangul_decomposition(cp):
    index = cp - 0xAC00
    lead, vowel, trail = 0x1100 + index // 588, 0x1161 + index % 588 // 28, 0x11A7 + index % 28
    return chr(lead) + chr(vowel) + (chr(trail) if trail != 0x11A7 else "")


def ask_normal_forms():
    """The decompositions, the combining classes and the pairs that compose."""
    canonical, compatibility = {}, {}
    for cp in CODE_POINTS:
        c = chr(cp)
        decomposed, compatible = NFD.normalize_str(c), NFKD.normalize_str(c)
        if cp in HANGUL:
            if decomposed != hangul_decomposition(cp) or compatible != decomposed or NFC.normalize_str(decomposed) != c:
                fail(f"the Hangul syllable {hexes(c)} is not decomposed by the algorithm of Unicode")
            continue
        if decomposed != c:
            canonical[cp] = decomposed
        if compatible != decomposed:
            compatibility[cp] = compatible

    # A mark goes before the marks of a higher class that come before it, and never past a starter: the order of
    # "\u0301" (230), the code point and "\u0316" (220) changes only when the code point is not a starter.
    marks = [cp for cp in CODE_POINTS if cp not in canonical and cp not in HANGUL
             and NFD.normalize_str(f"\u0301{chr(cp)}\u0316") != f"\u0301{chr(cp)}\u0316"]
    classes = {cp: unicodedata.combining(chr(cp)) for cp in marks}
    if 0 in classes.values():
        fail("a mark of tokenizers is a starter in unicodedata: " + hexes(chr(next(cp for cp, v in classes.items() if v == 0))))
    references = {}
    for cp in marks:
        references.setdefault(classes[cp], cp)
    for cp in marks:
        for value, reference in references.items():
            if reference == cp:
                continue
            after = NFD.normalize_str(chr(cp) + chr(reference)) == chr(reference) + chr(cp)
            before = NFD.normalize_str(chr(reference) + chr(cp)) == chr(cp) + chr(reference)
            if (after, before) != (classes[cp] > value, classes[cp] < value):
                fail(f"the combining class {classes[cp]} of {hexes(chr(cp))} does not order it as tokenizers does")

    pairs = {}
    for cp, decomposed in canonical.items():
        mapping = unicodedata.decomposition(chr(cp)).split()
        if len(mapping) == 2 and not mapping[0].startswith("<"):
            first, second = (int(part, 16) for part in mapping)
            if NFC.normalize_str(chr(first) + chr(second)) == chr(cp):
                pairs[first, second] = cp
    composites = {cp for cp in canonical if NFC.normalize_str(chr(cp)) == chr(cp)}
    if composites != set(pairs.values()):
        fail(f"{len(composites ^ set(pairs.values()))} composites of tokenizers have no pair in unicodedata")
    return canonical, compatibility, classes, pairs


def normalize(text, compatibility_mode, compose, tables):
    """The normal form of a text with the tables, as UnicodeTables.cs computes it."""
    canonical, compatibility, classes, pairs = tables
    decomposed = []
    for c in text:
        cp = ord(c)
        if cp in HANGUL:
            decomposed.extend(hangul_decomposition(cp))
        else:
            decomposed.extend((compatibility_mode and compatibility.get(cp)) or canonical.get(cp) or c)
    # Canonical ordering: a stable sort of each run of marks by class.
    start = 0
    while start < len(decomposed):
        if classes.get(ord(decomposed[start]), 0) == 0:
            start += 1
            continue
        end = start
        while end < len(decomposed) and classes.get(ord(decomposed[end]), 0) != 0:
            end += 1
        decomposed[start:end] = sorted(decomposed[start:end], key=lambda c: classes[ord(c)])
        start = end
    if not compose:
        return "".join(decomposed)
    composed = []
    starter = None
    last_class = -1
    for c in decomposed:
        cp, value = ord(c), classes.get(ord(c), 0)
        # Not blocked: right after the starter, or after marks of lower classes.
        if starter is not None and (last_class == 0 or last_class < value):
            first = ord(composed[starter])
            joined = None
            if 0x1100 <= first < 0x1113 and 0x1161 <= cp < 0x1176:
                joined = 0xAC00 + ((first - 0x1100) * 21 + cp - 0x1161) * 28
            elif first in HANGUL and (first - 0xAC00) % 28 == 0 and 0x11A7 < cp < 0x11C3:
                joined = first + cp - 0x11A7
            elif (first, cp) in pairs:
                joined = pairs[first, cp]
            if joined is not None:
                composed[starter] = chr(joined)
                continue
        if value == 0:
            starter = len(composed)
        last_class = value
        composed.append(c)
    return "".join(composed)


def check_normal_forms(tables):
    for cp in CODE_POINTS:
        c = chr(cp)
        for form, compatibility_mode, compose in ((NFD, False, False), (NFKD, True, False), (NFC, False, True), (NFKC, True, True)):
            if normalize(c, compatibility_mode, compose, tables) != form.normalize_str(c):
                fail(f"the tables do not give the normal forms of {hexes(c)}")
    marks = sorted(tables[2])
    letters = [0x41, 0x61, 0x45, 0x55, 0x3B1, 0x3C9, 0x1100, 0x1161, 0x11A8, 0xAC00, 0xAC01, 0x304B, 0x3099, 0x0B47, 0x0B57, 0x1E63, 0x212B]
    pool = marks + letters * 20 + [first for first, _ in tables[3]] + [second for _, second in tables[3]]
    rng = random.Random(0)
    for _ in range(200_000):
        text = "".join(chr(rng.choice(pool)) for _ in range(rng.randint(1, 6)))
        for form, compatibility_mode, compose in ((NFD, False, False), (NFKD, True, False), (NFC, False, True), (NFKC, True, True)):
            if normalize(text, compatibility_mode, compose, tables) != form.normalize_str(text):
                fail(f"the tables do not give the normal forms of {hexes(text)}")


# ---------------------------------------------------------------------------------------------------------------------
# Graphemes
# ---------------------------------------------------------------------------------------------------------------------

BREAKS = ["Other", "CR", "LF", "Control", "Extend", "ZWJ", "RegionalIndicator", "Prepend", "SpacingMark", "L", "V", "T", "LV", "LVT"]
REGEX_BREAKS = {"CR": "CR", "LF": "LF", "Control": "Control", "Extend": "Extend", "ZWJ": "ZWJ", "Regional_Indicator": "RegionalIndicator",
                "Prepend": "Prepend", "SpacingMark": "SpacingMark", "L": "L", "V": "V", "T": "T", "LV": "LV", "LVT": "LVT"}
INDIC = ["None", "Consonant", "Extend", "Linker"]


def charsmap(rules):
    """The precompiled_charsmap of a Precompiled normalizer that replaces each key by its value."""
    spec = sentencepiece.SentencePieceNormalizer(norm_map=list(rules)).serialized_normalizer_spec()
    index = 0
    while index < len(spec):
        field = spec[index]
        index += 1
        length = shift = 0
        while True:
            byte = spec[index]
            index += 1
            length |= (byte & 0x7F) << shift
            shift += 7
            if byte < 0x80:
                break
        if field == (2 << 3 | 2):
            return bytes(spec[index:index + length])
        index += length
    fail("sentencepiece wrote no precompiled_charsmap")


def precompiled(rules):
    return normalizers.Precompiled(list(charsmap(rules)))


def regex_graphemes():
    """The grapheme cluster properties of the regex module."""
    text = "".join(chr(cp) for cp in CODE_POINTS)

    def members(pattern):
        return {ord(c) for match in regex.finditer(pattern + "+", text) for c in match.group(0)}

    breaks = {}
    for name, ours in REGEX_BREAKS.items():
        for cp in members(r"\p{Grapheme_Cluster_Break=" + name + "}"):
            breaks[cp] = ours
    pictographic = members(r"\p{Extended_Pictographic}")
    indic = {}
    for name in INDIC[1:]:
        for cp in members(r"\p{InCB=" + name + "}"):
            indic[cp] = name
    return breaks, pictographic, indic


def segments(text, graphemes):
    """The extended grapheme clusters of a text with the tables, as UnicodeTables.cs finds them."""
    breaks, pictographic, indic = graphemes
    clusters = []
    start = 0
    while start < len(text):
        end = start + 1
        previous = breaks.get(ord(text[start]), "Other")
        regional = 1 if previous == "RegionalIndicator" else 0
        emoji = ord(text[start]) in pictographic  # an Extended_Pictographic, then Extend characters
        emoji_joined = False                       # and then a ZWJ
        conjunct = indic.get(ord(text[start])) == "Consonant"  # a consonant, then Extend and Linker characters
        linked = False                                          # with a Linker among them
        while end < len(text):
            cp = ord(text[end])
            current = breaks.get(cp, "Other")
            if previous == "CR" and current == "LF":
                joins = True
            elif previous in ("Control", "CR", "LF") or current in ("Control", "CR", "LF"):
                joins = False
            elif previous == "L" and current in ("L", "V", "LV", "LVT"):
                joins = True
            elif previous in ("LV", "V") and current in ("V", "T"):
                joins = True
            elif previous in ("LVT", "T") and current == "T":
                joins = True
            elif current in ("Extend", "ZWJ", "SpacingMark") or previous == "Prepend":
                joins = True
            elif conjunct and linked and indic.get(cp) == "Consonant":
                joins = True
            elif emoji_joined and cp in pictographic:
                joins = True
            elif previous == "RegionalIndicator" and current == "RegionalIndicator" and regional % 2 == 1:
                joins = True
            else:
                joins = False
            if not joins:
                break

            emoji_joined = emoji and current == "ZWJ"
            emoji = (emoji and current == "Extend") or cp in pictographic
            kind = indic.get(cp)
            if kind == "Consonant":
                conjunct, linked = True, False
            elif conjunct and kind in ("Extend", "Linker"):
                linked = linked or kind == "Linker"
            else:
                conjunct = linked = False
            regional = regional + 1 if current == "RegionalIndicator" else 0
            previous = current
            end += 1
        clusters.append(text[start:end])
        start = end
    return clusters


def apply_precompiled(text, rules, graphemes):
    """What a Precompiled normalizer does with a text, as PrecompiledNormalizer reads it."""
    out = []
    for cluster in segments(text, graphemes):
        if len(cluster.encode("utf-8")) < 6:
            prefix = next((cluster[:n] for n in range(1, len(cluster) + 1) if cluster[:n] in rules), None)
            if prefix is not None:
                out.append(rules[prefix])
                continue
        out.extend(rules.get(c, c) for c in cluster)
    return "".join(out)


def ask_graphemes():
    """The grapheme cluster properties: those of the regex module, but where tokenizers does otherwise."""
    breaks, pictographic, indic = regex_graphemes()
    graphemes = (breaks, pictographic, indic)
    probes = [cp for cp in CODE_POINTS if cp != 0]
    marker = "\uE000"

    # Each family puts each code point in a short text, with a Precompiled normalizer that maps one key per text to
    # a marker. A key shorter than 6 bytes in UTF-8 is found only when it is a whole cluster, or the start of one, so
    # the marker shows where tokenizers puts the boundaries around the code point.
    families = [
        ("after a letter", lambda c: f"a{c}", lambda c: f"a{c}", 4),
        ("before a letter", lambda c: f"{c}a", lambda c: f"{c}a", 4),
        ("before a mark", lambda c: f"{c}\u0301", lambda c: f"{c}\u0301", 3),
        ("after an emoji and a joiner", lambda c: f"\u00A9\u200D{c}", lambda c: "\u00A9\u200D", 4),
        ("before a joiner and an emoji", lambda c: f"{c}\u200D\u00A9", lambda c: f"{c}\u200D", 2),
        ("after a consonant and a linker", lambda c: f"\u0915\u094D{c}\u0301", lambda c: f"{c}\u0301", 3),
        ("between two consonants", lambda c: f"\u0915{c}\u0915\u0301", lambda c: "\u0915\u0301", 4),
        ("between a linker and a consonant", lambda c: f"\u0915\u094D{c}\u0915\u0301", lambda c: "\u0915\u0301", 4),
        ("before a linker and a consonant", lambda c: f"{c}\u094D\u0915\u0301", lambda c: "\u0915\u0301", 4),
    ]
    for jamo in ("\u1100", "\u1161", "\u11A8", "\uAC00", "\uAC01"):
        families.append((f"after {hexes(jamo)}", lambda c, j=jamo: f"{j}{c}\u0301", lambda c: f"{c}\u0301", 3))
        families.append((f"before {hexes(jamo)}", lambda c, j=jamo: f"{c}{j}\u0301", lambda c, j=jamo: f"{j}\u0301", 3))

    # The keys that can be found in the text of a code point are those of the code points in that text.
    def same(family, normalizer, cp):
        _, text, key, longest = family
        sample = text(chr(cp))
        rules = {key(c): marker for c in set(sample) if ord(c) != 0 and len(c.encode("utf-8")) <= longest}
        return normalizer.normalize_str(sample) == apply_precompiled(sample, rules, graphemes)

    normalizers_of = []
    different = set()
    for family in families:
        _, _, key, longest = family
        members = [cp for cp in probes if len(chr(cp).encode("utf-8")) <= longest]
        normalizer = precompiled({key(chr(cp)): marker for cp in members}.items())
        normalizers_of.append((family, normalizer, members))
        different.update(cp for cp in members if not same(family, normalizer, cp))

    # Where tokenizers does otherwise, the regex module knows a newer Unicode: the code point gets no properties, as
    # in a Unicode that does not have it yet, or else the properties closest to those of the regex module that give
    # what tokenizers does.
    def candidates(original):
        yield "Other", False, "None"
        every = [(kind, emoji, conjunct) for kind in BREAKS for emoji in (False, True) for conjunct in INDIC]
        yield from sorted(every, key=lambda properties: sum(a != b for a, b in zip(original, properties)))

    corrections = {}
    for cp in sorted(different):
        original = (breaks.get(cp, "Other"), cp in pictographic, indic.get(cp, "None"))
        for kind, emoji, conjunct in candidates(original):
            breaks[cp] = kind
            (pictographic.add if emoji else pictographic.discard)(cp)
            indic[cp] = conjunct
            if all(same(family, normalizer, cp) for family, normalizer, members in normalizers_of if cp in members):
                corrections[cp] = (original, (kind, emoji, conjunct))
                break
        else:
            fail(f"no grapheme properties of {hexes(chr(cp))} give what tokenizers does")
    for table in (breaks, indic):
        for cp in [cp for cp, value in table.items() if value in ("Other", "None")]:
            del table[cp]

    # Random texts, with a normalizer that maps short sequences, and single code points, to markers of their own.
    by_kind = {}
    for cp in probes:
        kind = (breaks.get(cp, "Other"), cp in pictographic, indic.get(cp, "None"), len(chr(cp).encode("utf-8")))
        by_kind.setdefault(kind, []).append(cp)
    rng = random.Random(0)
    pool = sorted({cp for members in by_kind.values() for cp in (members[0], members[-1], rng.choice(members))})
    pool += [0x61, 0x0D, 0x0A, 0xA9, 0xAE, 0x200D, 0x0301, 0x0903, 0x0600, 0x0915, 0x094D, 0x093C, 0x1100, 0x1161, 0x11A8,
             0xAC00, 0xAC01, 0x1F1E6, 0x1F1E7, 0x1F600, 0x1F3FB, 0x2764, 0xFE0F]
    short = sorted({chr(cp) for cp in pool if len(chr(cp).encode("utf-8")) <= 2}) + ["\u1161", "\u11A8", "\u0915", "\u200D", "\u0301"]
    keys = {a + b for a in short for b in short if len((a + b).encode("utf-8")) < 6}
    keys |= {a + b + c for a in short[:40] for b in short[:40] for c in short[:40] if len((a + b + c).encode("utf-8")) < 6}
    keys |= {chr(cp) for cp in pool[::7]}
    rules = {key: f"<{index}>" for index, key in enumerate(sorted(keys))}
    normalizer = precompiled(rules.items())
    for _ in range(300_000):
        text = "".join(chr(rng.choice(pool)) for _ in range(rng.randint(1, 7)))
        if normalizer.normalize_str(text) != apply_precompiled(text, rules, graphemes):
            fail(f"the graphemes of {hexes(text)} are not those of tokenizers")
    return graphemes, corrections


# ---------------------------------------------------------------------------------------------------------------------
# C#
# ---------------------------------------------------------------------------------------------------------------------

def ranges(values):
    """(start, value) wherever the value changes, over all code points; a code point missing from values has 0."""
    starts, previous = [], None
    for cp in range(0x110000):
        value = values.get(cp, 0)
        if value != previous:
            starts.append((cp, value))
            previous = value
    return starts


def array(name, element, numbers, comment, per_line=12):
    lines = [f"    // {line}" for line in comment]
    lines.append(f"    private static readonly {element}[] {name} =")
    lines.append("    [")
    for i in range(0, len(numbers), per_line):
        lines.append("        " + " ".join(f"0x{n:X}," for n in numbers[i:i + per_line]))
    lines.append("    ];")
    return "\n".join(lines)


def write(path, flags, lower, tables, graphemes):
    canonical, compatibility, classes, pairs = tables
    breaks, pictographic, indic = graphemes

    single_lower = sorted((cp, ord(value)) for cp, value in lower.items() if len(value) == 1)
    longer_lower = {cp: value for cp, value in lower.items() if len(value) != 1}
    if longer_lower != {0x130: "i\u0307"}:
        fail(f"more than U+0130 has a lower case longer than a character: {sorted(longer_lower)}")

    grapheme_values = {}
    for cp in range(0x110000):
        kind = breaks.get(cp, "Other")
        if cp in HANGUL:
            if kind != ("LV" if (cp - 0xAC00) % 28 == 0 else "LVT"):
                fail(f"the Hangul syllable U+{cp:04X} is {kind}")
            kind = "LV"
        value = BREAKS.index(kind) | (0x10 if cp in pictographic else 0) | (INDIC.index(indic.get(cp, "None")) << 5)
        if value:
            grapheme_values[cp] = value

    def flat(table):
        numbers = []
        for cp in sorted(table):
            numbers += [cp, len(table[cp])] + [ord(c) for c in table[cp]]
        return numbers

    property_ranges, class_ranges, grapheme_ranges = ranges(flags), ranges(classes), ranges(grapheme_values)
    sections = [
        array("PropertyStarts", "int", [cp for cp, _ in property_ranges],
              ["The character properties, by range: each range starts at its code point and ends where the next one starts."]),
        array("PropertyValues", "ushort", [value for _, value in property_ranges], ["The CharacterProperties of each range."]),
        array("CombiningClassStarts", "int", [cp for cp, _ in class_ranges], ["The canonical combining classes, by range."]),
        array("CombiningClassValues", "byte", [value for _, value in class_ranges], ["The class of each range."]),
        array("LowerCaseKeys", "int", [cp for cp, _ in single_lower],
              ["The characters with a lower case, but U+0130, whose lower case is i and U+0307."]),
        array("LowerCaseValues", "int", [value for _, value in single_lower], ["Their lower case."]),
        array("CanonicalDecompositions", "int", flat(canonical),
              ["The canonical decompositions, but those of the Hangul syllables: the code point, the length, then the decomposition."]),
        array("CompatibilityDecompositions", "int", flat(compatibility),
              ["The compatibility decompositions where they are not the canonical ones, as above."]),
        array("Compositions", "int", [n for (first, second), composite in sorted(pairs.items()) for n in (first, second, composite)],
              ["The pairs that compose, but the Hangul ones: the first character, the second one, then the composite."]),
        array("GraphemeStarts", "int", [cp for cp, _ in grapheme_ranges],
              ["The grapheme cluster properties, by range. The Hangul syllables are all LV here: those with a final consonant are LVT."]),
        array("GraphemeValues", "byte", [value for _, value in grapheme_ranges],
              ["The GraphemeBreak of each range, with 0x10 for Extended_Pictographic, and the Indic_Conjunct_Break",
               "shifted left by 5: 1 for Consonant, 2 for Extend, 3 for Linker."]),
    ]

    properties = "\n\n".join(f"    /// <summary>{summary}</summary>\n    {name} = 1 << {i}," for i, (name, summary) in enumerate(PROPERTIES))
    breaks_enum = "\n".join(f"    {name}," for name in BREAKS)
    indic_enum = "\n".join(f"    {name}," for name in INDIC)
    body = "\n\n".join(sections)
    text = f"""// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// <auto-generated>
// Written by UnicodeTables.py from tokenizers {tokenizers.__version__}, sentencepiece {sentencepiece.__version__} and regex {regex.__version__}.
// Run the script again instead of changing this file.
// </auto-generated>

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>The properties of a character for the normalizers and the pre-tokenizers of Hugging Face tokenizers.</summary>
[Flags]
internal enum CharacterProperties : ushort
{{
    None = 0,

{properties}
}}

/// <summary>The Grapheme_Cluster_Break property of Unicode.</summary>
internal enum GraphemeBreak : byte
{{
{breaks_enum}
}}

/// <summary>The Indic_Conjunct_Break property of Unicode.</summary>
internal enum IndicConjunctBreak : byte
{{
{indic_enum}
}}

internal static partial class UnicodeTables
{{
{body}
}}
"""
    with open(path, "w", encoding="utf-8", newline="\n") as file:
        file.write(text)


def main():
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python UnicodeTables.py UnicodeTables.g.cs")
    flags, lower = ask_properties()
    print("properties: done", file=sys.stderr)
    tables = ask_normal_forms()
    check_normal_forms(tables)
    print("normal forms: done", file=sys.stderr)
    graphemes, corrections = ask_graphemes()
    for cp, (regex_value, value) in corrections.items():
        print(f"U+{cp:04X}: {regex_value} in regex, {value} in tokenizers", file=sys.stderr)
    write(sys.argv[1], flags, lower, tables, graphemes)


if __name__ == "__main__":
    main()
