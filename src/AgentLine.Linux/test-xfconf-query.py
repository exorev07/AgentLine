#!/usr/bin/env python3
# A stand-in for xfconf-query, for test.sh and test-install.sh: it keeps the xfce4-panel channel
# in a JSON file ($FAKE_XFCONF), so the tests never reach a real panel's settings. Run under the
# name xfce4-panel it does nothing. Knows only the options AgentLine uses, and prints what the
# real one (4.18) prints for them.
import json, os, sys

if os.path.basename(sys.argv[0]) == "xfce4-panel":
    sys.exit(0)
path = os.environ["FAKE_XFCONF"]
store = json.load(open(path)) if os.path.exists(path) else {}

prop = ""
listing = verbose = array = reset = recursive = create = False
types, values = [], []
args = sys.argv[1:]
while args:
    a = args.pop(0)
    if a == "-c": assert args.pop(0) == "xfce4-panel"
    elif a == "-p": prop = args.pop(0)
    elif a == "-t": types.append(args.pop(0))
    elif a == "-s": values.append(args.pop(0))
    elif a == "-l": listing = True
    elif a == "-lv": listing = verbose = True
    elif a == "-a": array = True
    elif a == "-r": reset = True
    elif a == "-R": recursive = True
    elif a == "-n": create = True
    else: sys.exit("stand-in xfconf-query: unknown option " + a)

def typed(t, v):
    if t == "int": return int(v)
    if t == "bool": return {"true": True, "false": False}[v]
    assert t == "string", t
    return v

def text(v):
    return str(v).lower() if isinstance(v, bool) else str(v)

missing = 'Property "%s" does not exist on channel "xfce4-panel".' % prop
if listing:
    for p in sorted(store):
        shown = "<<UNSUPPORTED>>" if isinstance(store[p], list) else text(store[p])
        print(p + "  " + shown if verbose else p)
elif reset:
    store = {p: v for p, v in store.items()
             if not (p == prop or (recursive and p.startswith(prop + "/")))}
elif values:
    if prop not in store and not create: sys.exit(missing)
    assert len(types) == len(values)
    new = [typed(t, v) for t, v in zip(types, values)]
    store[prop] = new if array or len(new) > 1 else new[0]
elif array or types:
    sys.exit("stand-in xfconf-query: no value given")
elif prop not in store:
    sys.exit(missing)
elif isinstance(store[prop], list):
    print("Value is an array with %d items:\n" % len(store[prop]))
    for v in store[prop]: print(text(v))
else:
    print(text(store[prop]))
if values or reset:
    json.dump(store, open(path, "w"), indent=1, sort_keys=True)
