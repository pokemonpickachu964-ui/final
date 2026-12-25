"""Static checks for the overlay tree.

Run from the overlay directory:

    python3 tools/check_static.py

There is no .NET SDK in the Linux development sandbox, so the C# side is verified statically:
brace/paren balance, namespaces that are used but do not exist, members that are used but never
declared, XAML handlers that have no code-behind method (and take the wrong event-argument type),
control names referenced from code-behind that no ``x:Name`` declares, and the test suites wired
into the hand-rolled harness. This is not a compiler: a successful run is *not* a build.

The control-name check only recognises names ending in a distinctive control suffix (Button, Check,
Slider, Radio, Layer, Surface), and it ignores an all-caps member after the dot so framework enums
such as MessageBoxButton.OK are not mistaken for controls. A typo that also breaks the suffix
(PinLayr) or that targets a TextBlock name is a compile error this script cannot see, which is
exactly why the Windows checklist exists.
"""
import pathlib, re, sys, xml.etree.ElementTree as ET

root = pathlib.Path(".")
cs = sorted(root.rglob("*.cs"))
xaml = sorted(root.rglob("*.xaml"))
csproj = sorted(root.rglob("*.csproj"))
sln = sorted(root.rglob("*.sln"))
props = sorted(root.rglob("*.props"))
problems = []
info = []

CRLF = b"\r\n"
TAB = b"\t"

# XAML event attributes this tree uses, and the handler signature WPF requires for each. A wrong
# argument type is a compile error, and it is one a static scan can actually prove.
EVENT_HANDLER_ARGS = {
    "Click": "RoutedEventArgs",
    "Checked": "RoutedEventArgs",
    "Unchecked": "RoutedEventArgs",
    "Loaded": "RoutedEventArgs",
    "TextChanged": "TextChangedEventArgs",
    "ValueChanged": "RoutedPropertyChangedEventArgs<double>",
    "SizeChanged": "SizeChangedEventArgs",
    "MouseLeftButtonDown": "MouseButtonEventArgs",
    "MouseLeftButtonUp": "MouseButtonEventArgs",
    "MouseRightButtonDown": "MouseButtonEventArgs",
    "MouseMove": "MouseEventArgs",
}

# Only these suffixes are distinctive enough to mean "a control this window declared" without
# colliding with a WPF type name (Canvas, Image, Grid ... are deliberately absent).
CONTROL_NAME_SUFFIXES = ("Button", "Check", "Slider", "Radio", "Layer", "Surface")

def strip_literals(text: str) -> str:
    """Remove string/char literals and comments so brace counting is meaningful."""
    out = []
    i = 0
    n = len(text)
    while i < n:
        c = text[i]
        if c == "/" and i + 1 < n and text[i+1] == "/":
            while i < n and text[i] != "\n":
                i += 1
        elif c == "/" and i + 1 < n and text[i+1] == "*":
            i += 2
            while i + 1 < n and not (text[i] == "*" and text[i+1] == "/"):
                i += 1
            i += 2
        elif text.startswith('"""', i):
            end = text.find('"""', i + 3)
            i = n if end < 0 else end + 3
        elif c == "@" and i + 1 < n and text[i + 1] == '"':
            # Verbatim string: "" is the only escape, and it must not end the literal.
            i += 2
            while i < n:
                if text[i] == '"':
                    if i + 1 < n and text[i + 1] == '"':
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
        elif c in ('"', "'"):
            quote = c
            i += 1
            while i < n:
                if text[i] == "\\":
                    i += 2
                    continue
                if text[i] == quote:
                    i += 1
                    break
                i += 1
        else:
            out.append(c)
            i += 1
    return "".join(out)

for f in cs + xaml + csproj + props:
    raw = f.read_bytes()
    if TAB in raw:
        problems.append(f"{f}: contains tab characters")
    for number, line in enumerate(raw.decode("utf-8", "replace").splitlines(), 1):
        if line != line.rstrip():
            problems.append(f"{f}:{number}: trailing whitespace")

for f in sln:
    if f.read_bytes().count(CRLF) == 0:
        problems.append(f"{f}: solution file should use CRLF")

for f in csproj + xaml + props:
    try:
        ET.parse(f)
    except ET.ParseError as exc:
        problems.append(f"{f}: XML parse error {exc}")

for f in cs:
    code = strip_literals(f.read_text(encoding="utf-8"))
    if code.count("{") != code.count("}"):
        problems.append(f"{f}: brace mismatch {code.count('{')} vs {code.count('}')}")
    if code.count("(") != code.count(")"):
        problems.append(f"{f}: paren mismatch {code.count('(')} vs {code.count(')')}")

ns_files = {}
types = {}
for f in cs:
    text = f.read_text(encoding="utf-8")
    m = re.search(r"^namespace\s+([\w.]+)\s*;", text, re.M)
    ns_files.setdefault(m.group(1) if m else "(none)", []).append(f.name)
    for tm in re.finditer(
        r"\b(?:public|internal)\s+(?:static\s+|sealed\s+|abstract\s+|readonly\s+|partial\s+)*"
        r"(?:class|struct|enum|interface|record)\s+(\w+)", text):
        types.setdefault(tm.group(1), set()).add(str(f))

for f in cs:
    for using in re.findall(r"^using\s+(OverlayAssistant[\w.]*);", f.read_text(encoding="utf-8"), re.M):
        if using not in ns_files:
            problems.append(f"{f}: using unknown namespace {using}")

# XAML handlers and classes
for f in xaml:
    text = f.read_text(encoding="utf-8")
    code_path = f.with_suffix(".xaml.cs")
    if not code_path.exists():
        problems.append(f"{f}: no code-behind")
        continue
    code_text = code_path.read_text(encoding="utf-8")
    for event, handler in re.findall(
            r'(?<![A-Za-z])(%s)="(\w+)"' % "|".join(EVENT_HANDLER_ARGS), text):
        if f"{handler}(" not in code_text:
            problems.append(f"{f}: handler {handler} missing in {code_path.name}")
            continue

        expected = EVENT_HANDLER_ARGS[event]
        signature = re.search(
            rf"void\s+{handler}\s*\(\s*object\??\s+\w+\s*,\s*{re.escape(expected)}\s+\w+",
            code_text)

        if signature is None:
            problems.append(
                f"{f}: handler {handler} does not take (object sender, {expected} e)")
    cls = re.search(r'x:Class="([\w.]+)"', text)
    if cls:
        ns = cls.group(1).rsplit(".", 1)[0]
        ctor = cls.group(1).rsplit(".", 1)[1]
        if f"namespace {ns};" not in code_text:
            problems.append(f"{f}: namespace {ns} missing in code-behind")
        if f"class {ctor}" not in code_text:
            problems.append(f"{f}: class {ctor} missing in code-behind")
        for name in re.findall(r'x:Name="(\w+)"', text):
            # A `<Name>_Click` handler declared by the XAML is a real reference too.
            used = re.search(rf"\b{name}\b|\b{name}_\w", code_text) is not None
            if re.search(rf"x:Name=\"{name}\"", text) and not used:
                info.append(f"{f.name}: x:Name {name} is defined but not referenced in code-behind")

        # The other direction: a control the code-behind uses but no x:Name declares. Renaming a
        # widget in the XAML and forgetting one reference is a compile error, and a common one.
        declared = set(re.findall(r'x:Name="(\w+)"', text))
        suspects = set()

        for suffix in CONTROL_NAME_SUFFIXES:
            for name, member in re.findall(rf"\b(\w*{suffix})\s*\.\s*([A-Za-z_]\w*)", code_text):
                # "MessageBoxButton.OK" is a framework enum, not a control this window declared: an
                # all-caps member after the dot gives it away. Control members are PascalCase.
                if member.isupper():
                    continue

                if name not in declared:
                    suspects.add(name)

        for name in sorted(suspects):
            problems.append(
                f"{code_path.name}: {name} is used but no x:Name in {f.name} declares it")

# cross-file member usage for our own types
object_members = {"Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals"}
member_re = re.compile(r"\b([A-Z]\w+)\.([A-Z]\w*)\b")
declared_members = {}
for name, paths in types.items():
    members = set()
    for path in paths:
        text = pathlib.Path(path).read_text(encoding="utf-8")
        members.update(re.findall(r"\b(\w+)\s*(?:<[^<>()\n]{0,80}>)?\s*(?:\(|\{|=>)", text))
        members.update(re.findall(r"(?:public|internal|private|protected)\s+[\w<>?,\[\]\.\s]+?\s(\w+)\s*(?:<[^<>()\n]{0,80}>)?\s*(?:\(|\{|=>|;)", text))
        # constants and static readonly fields
        members.update(re.findall(r"\bconst\s+[\w<>?\[\]\.]+\s+(\w+)", text))
        members.update(re.findall(r"\bstatic\s+readonly\s+[\w<>?\[\]\.]+\s+(\w+)", text))
        # enum members
        for block in re.findall(r"\benum\s+\w+\s*\{(.*?)\}", text, re.S):
            members.update(re.findall(r"^\s*(\w+)\s*(?:=|,|$)", block, re.M))
    declared_members[name] = members

unknown = {}
for f in cs:
    text = strip_literals(f.read_text(encoding="utf-8"))
    for owner, member in member_re.findall(text):
        if owner in types and member not in declared_members[owner] and member not in object_members:
            unknown.setdefault(f"{owner}.{member}", []).append(str(f))

for key, where in sorted(unknown.items()):
    problems.append(f"member {key} is used but not declared in {where[0]}")

# argument counts for calls qualified by one of our own static classes. Overloaded methods and
# methods with default parameters are skipped, because those are exactly the cases where a static
# arity test would be wrong.
def split_top_level(text: str) -> list:
    """Split a parameter/argument list on commas that are not nested or inside a string."""
    parts, stack, current, i = [], [], "", 0
    while i < len(text):
        c = text[i]
        next_char = text[i + 1] if i + 1 < len(text) else ""

        if c == '"':
            current += c
            i += 1
            while i < len(text):
                current += text[i]
                if text[i] == "\\":
                    i += 1
                    if i < len(text):
                        current += text[i]
                elif text[i] == '"':
                    break
                i += 1
        elif c in "([{":
            stack.append(c)
            current += c
        elif c == "<" and current and (current[-1].isalnum() or current[-1] in "_>.") and next_char != "=":
            # A generic argument list, not a comparison: "Count > 0" and "x <= y" must not move
            # the split point.
            stack.append("<")
            current += c
        elif c == ">":
            if stack and stack[-1] == "<" and next_char != "=":
                stack.pop()
            current += c
        elif c in ")]}":
            if stack:
                stack.pop()
            current += c
        elif c == "," and not stack:
            parts.append(current)
            current = ""
        else:
            current += c
        i += 1
    if current.strip():
        parts.append(current)
    return parts


def paren_body(text: str, open_index: int) -> str:
    """Text between the parentheses starting at open_index, ignoring parens inside literals."""
    depth, i = 1, open_index
    while i < len(text) and depth:
        c = text[i]
        if c == '"':
            i += 1
            while i < len(text):
                if text[i] == "\\":
                    i += 2
                    continue
                if text[i] == '"':
                    break
                i += 1
        elif c == "(":
            depth += 1
        elif c == ")":
            depth -= 1
        i += 1
    return text[open_index:i - 1]


static_arities = {}
for name, paths in types.items():
    declared = {}
    for path in paths:
        text = pathlib.Path(path).read_text(encoding="utf-8")
        if f"static class {name}" not in text:
            continue
        for match in re.finditer(
                r"public\s+static\s+(?:async\s+)?[\w<>?,\[\]\.\s]+?\s(\w+)\s*(?:<[^<>()\n]*>)?\s*\(",
                text):
            method = match.group(1)
            params = paren_body(text, match.end())
            has_default = any("=" in part for part in split_top_level(params))
            arity = len(split_top_level(params))
            declared.setdefault(method, set()).add(arity)
            if has_default:
                declared[method].add(-1)  # marker: never check this method

    if declared:
        static_arities[name] = {m: a for m, a in declared.items()}

for f in cs:
    # Kept unstripped on purpose: split_top_level already understands string literals, whereas
    # stripping them would leave empty argument slots and make every count wrong.
    text = f.read_text(encoding="utf-8")
    for match in re.finditer(r"\b(\w+)\s*\.\s*(\w+)\s*(?:<[^<>()\n]*>)?\s*\(", text):
        owner, method = match.group(1), match.group(2)
        methods = static_arities.get(owner)
        if not methods or method not in methods:
            continue
        line_start = text.rfind("\n", 0, match.start()) + 1
        if text[line_start:match.start()].lstrip().startswith(("//", "*")):
            continue  # a call inside a comment is prose, not code
        allowed = methods[method]
        if -1 in allowed or len(allowed) != 1:
            continue  # default parameters or overloads: not checkable statically
        inner = paren_body(text, match.end())
        if any(":" in part for part in split_top_level(inner)):
            continue  # named arguments are matched by name, not position
        got = len(split_top_level(inner))
        if got not in allowed:
            problems.append(
                f"{f}: {owner}.{method} called with {got} argument(s), declared with "
                f"{sorted(allowed)[0]}")

# test suites wired into the harness
harness = pathlib.Path("tests/Overlay.Core.Tests/Harness.cs").read_text(encoding="utf-8")
suites = re.findall(r'\("(\w+)",\s*(\w+)\.Run\)', harness)
test_sources = {p: p.read_text(encoding="utf-8") for p in pathlib.Path("tests/Overlay.Core.Tests").glob("*.cs")}
for label, suite in suites:
    text = next((t for t in test_sources.values() if f"class {suite}" in t), None)
    if text is None:
        problems.append(f"harness references missing suite class {suite}")
    elif not re.search(rf"class {suite}.*?public static void Run\(\)", text, re.S):
        problems.append(f"{suite}: no public static Run()")

print(f"cs={len(cs)} xaml={len(xaml)} csproj={len(csproj)} sln={len(sln)} namespaces={len(ns_files)} types={len(types)} suites={len(suites)}")
if info:
    print("\nnotes:")
    for entry in info:
        print("  -", entry)
if problems:
    print("\nPROBLEMS:")
    for p in problems:
        print("  -", p)
    sys.exit(1)
print("\nstatic checks: OK")
