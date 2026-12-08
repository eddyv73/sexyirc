(function (tooBig, limit, maxDepth) {
  'use strict';
  const G = globalThis, apply = Reflect.apply, defineProperty = Object.defineProperty, keys = Object.keys;
  const getPrototypeOf = Object.getPrototypeOf, getOwnPropertyDescriptor = Object.getOwnPropertyDescriptor, hasOwn = Object.hasOwn;
  const construct = Reflect.construct, ownKeysOf = Reflect.ownKeys, RegExpC = RegExp, RP = RegExp.prototype, builtinExec = RP.exec;
  const sourceOf = getOwnPropertyDescriptor(RP, 'source').get;
  const maxInput = 1000000, maxSource = 10000;
  const isArray = Array.isArray, Obj = Object, Str = String, Num = Number, RangeErr = RangeError, TypeErr = TypeError;
  const AP = Array.prototype, SP = String.prototype, FP = Function.prototype, J = JSON, min = Math.min, floor = Math.floor;
  const SetC = Set, setHas = Set.prototype.has, setAdd = Set.prototype.add, setDelete = Set.prototype.delete;
  const WeakMapC = WeakMap, wmGet = WeakMap.prototype.get, wmSet = WeakMap.prototype.set;
  const numberValue = Number.prototype.valueOf, stringValue = String.prototype.valueOf;
  const booleanValue = Boolean.prototype.valueOf, bigintValue = BigInt.prototype.valueOf;
  const nativeStringify = J.stringify, symbolReplace = Symbol.replace, slice = SP.slice;
  const maxChars = limit / 2;

  for (const name of ['ArrayBuffer', 'SharedArrayBuffer', 'DataView', 'Atomics', 'ShadowRealm', 'WebAssembly',
    'Int8Array', 'Uint8Array', 'Uint8ClampedArray', 'Int16Array', 'Uint16Array', 'Int32Array', 'Uint32Array',
    'Float16Array', 'Float32Array', 'Float64Array', 'BigInt64Array', 'BigUint64Array',
    'FinalizationRegistry', 'WeakRef', 'Proxy', 'Reflect', 'Iterator', 'AsyncIterator'])
    delete G[name];
  const iteratorProto = getPrototypeOf(getPrototypeOf([][Symbol.iterator]()));
  const asyncIteratorProto = getPrototypeOf(getPrototypeOf((async function* () {}).prototype));
  for (const name of ['map', 'filter', 'take', 'drop', 'flatMap']) {
    delete iteratorProto[name];
    delete asyncIteratorProto[name];
  }

  const check = chars => { if (chars > maxChars) tooBig(); };
  const tooDeep = () => new RangeErr('demasiados niveles anidados (máximo ' + maxDepth + ')');
  const define = (o, name, body) => defineProperty(o, name, {
    value: ({ [name](...a) { return body(this, a); } })[name], writable: true, configurable: true,
  });
  const text = v => {
    if (v === null || v === undefined) throw new TypeErr('called on null or undefined');
    return Str(v);
  };
  const toLength = v => { const n = Num(v); return n > 0 ? (n < 9007199254740991 ? n - n % 1 : 9007199254740991) : 0; };
  const put = (array, i, v) => defineProperty(array, i, { value: v, writable: true, enumerable: true, configurable: true });
  // The primitive inside a Number, String, Boolean or BigInt object (one made by those constructors), or `v`.
  const NP = Number.prototype, StrP = String.prototype, BP = Boolean.prototype, BIP = BigInt.prototype;
  const unwrap = v => {
    const p = getPrototypeOf(v);
    const read = p === NP ? numberValue : p === StrP ? stringValue : p === BP ? booleanValue : p === BIP ? bigintValue : null;
    if (read === null) return v;
    try { return apply(read, v, []); } catch (e) { return v; }
  };

  // The depth of a bound function: one more than the deepest bound function it holds, as the target or as an
  // argument (Function.prototype.call.bind(f), [].forEach.bind(a, f)…).
  const bind = FP.bind, bindDepth = new WeakMapC();
  define(FP, 'bind', (self, a) => {
    let depth = apply(wmGet, bindDepth, [self]) || 0;
    const deeper = v => { const d = apply(wmGet, bindDepth, [v]) || 0; if (d > depth) depth = d; };
    for (let i = 0; i < a.length; i++) {
      const v = a[i];
      deeper(v);
      // apply and forEach take their functions from an array (or array-like) argument: one level in.
      if (typeof v === 'object' && v !== null)
        for (let j = 0, n = toLength(v.length); j < n; j++) deeper(v[j]);
    }
    depth++;
    if (depth > maxDepth) throw tooDeep();
    const bound = apply(bind, self, a);
    apply(wmSet, bindDepth, [bound, depth]);
    return bound;
  });

  const repeat = SP.repeat, padStart = SP.padStart, padEnd = SP.padEnd;
  define(SP, 'repeat', (self, a) => { const s = text(self), n = Num(a[0]); check(s.length * n); return apply(repeat, s, [n]); });
  define(SP, 'padStart', (self, a) => {
    const s = text(self), n = Num(a[0]), f = a[1] === undefined ? undefined : Str(a[1]);
    check(n);
    return apply(padStart, s, [n, f]);
  });
  define(SP, 'padEnd', (self, a) => {
    const s = text(self), n = Num(a[0]), f = a[1] === undefined ? undefined : Str(a[1]);
    check(n);
    return apply(padEnd, s, [n, f]);
  });
  define(SP, 'concat', (self, a) => {
    let out = text(self), n = out.length;
    for (let i = 0; i < a.length; i++) { a[i] = Str(a[i]); n += a[i].length; }
    check(n);
    for (let i = 0; i < a.length; i++) out += a[i];
    return out;
  });

  // A replacement for `s`, ready for the original: a function counts what it returns; a string is refused when
  // input × replacement could pass the budget ("$`" and "$'" add up to all of s at every match).
  const replacementFor = (s, replacement) => {
    if (typeof replacement === 'function') {
      const fn = replacement;
      let made = 0;
      return function (...m) { const r = Str(apply(fn, undefined, m)); made += r.length; check(s.length + made); return r; };
    }
    const r = Str(replacement);
    let sides = 0;
    for (let i = 0; i < r.length - 1; i++)
      if (r[i] === '$' && (r[i + 1] === '`' || r[i + 1] === "'")) sides++;
    check(s.length * (r.length > 1 ? r.length : 1) + sides * s.length * s.length);
    return r;
  };
  for (const name of ['replace', 'replaceAll']) {
    const original = SP[name];
    define(SP, name, (self, a) => {
      const s = text(self);
      let pattern = a[0];
      if (pattern === null || (typeof pattern !== 'object' && typeof pattern !== 'function')) pattern = Str(pattern);
      return apply(original, s, [pattern, replacementFor(s, a[1])]);
    });
  }
  // A script's own exec could hand the native replace huge captures, many times over: only the built-in one
  // is allowed. Found through the descriptors, so no getter runs (and none can answer differently later).
  const defineSymbol = (o, symbol, body) => defineProperty(o, symbol, {
    value: ({ [symbol](...a) { return body(this, a); } })[symbol], writable: true, configurable: true,
  });
  // replace, match, split and matchAll run on a clone of the RegExp: same source (internal) and flags (read
  // through the built-in getters, which use the internal slots), and no own properties. Nothing the script put on
  // the object is consulted, and what it may have changed on RegExp.prototype is either checked (replace, match)
  // or out of the way (split, matchAll: a prototype of their own holding the built-in exec and flag getters), so
  // no toString or getter can swap in an exec that hands the native code huge captures. A value that is not a
  // real RegExp is refused. Every argument is coerced before any of this.
  const flagNames = ['hasIndices', 'global', 'ignoreCase', 'multiline', 'dotAll', 'unicode', 'unicodeSets', 'sticky'];
  const flagLetters = ['d', 'g', 'i', 'm', 's', 'u', 'v', 'y'];
  const privateProto = Obj.create(null);
  for (const name of ['exec', 'flags', 'source', ...flagNames]) {
    const d = getOwnPropertyDescriptor(RP, name);
    if (d !== undefined) defineProperty(privateProto, name, d);
  }
  const setPrototypeOf = Obj.setPrototypeOf;
  // split and matchAll build their own matcher through the species constructor: the clone's is this one, which
  // makes another private clone (never a RegExp a script can reach).
  const PrivateRegExp = function (p, f) { const r = construct(RegExpC, [p, f]); setPrototypeOf(r, privateProto); return r; };
  defineProperty(PrivateRegExp, Symbol.species, { value: PrivateRegExp });
  defineProperty(privateProto, 'constructor', { value: PrivateRegExp });
  const flagGetters = [];
  for (let i = 0; i < flagNames.length; i++) {
    const d = getOwnPropertyDescriptor(RP, flagNames[i]);
    flagGetters[i] = d === undefined ? null : d.get;
  }
  // run(clone, groups): groups is a function giving the number of capture groups. replace and match write
  // lastIndex back (writeBack) and run on a plain clone; split and matchAll leave lastIndex alone, as the spec
  // does, and run on a private one.
  // replace and match keep Jint's fast path (the private prototype makes its generic replace quadratic): their
  // clone is a plain RegExp, and the call is refused unless exec, flags and the flag getters, looked up from
  // RegExp.prototype through descriptors only, are still the built-in ones.
  const guardNames = ['exec', 'flags', ...flagNames], guardDescs = [];
  for (let i = 0; i < guardNames.length; i++) guardDescs[i] = getOwnPropertyDescriptor(RP, guardNames[i]);
  const untouched = () => {
    for (let i = 0; i < guardNames.length; i++) {
      let found;
      for (let o = RP; o !== null && found === undefined; o = getPrototypeOf(o)) found = getOwnPropertyDescriptor(o, guardNames[i]);
      const want = guardDescs[i];
      if (want === undefined ? found !== undefined
          : found === undefined || (hasOwn(want, 'value')
            ? !hasOwn(found, 'value') || found.value !== want.value
            : !hasOwn(found, 'get') || found.get !== want.get)) return false;
    }
    return true;
  };
  const onClone = (self, writeBack, run) => {
    const source = sourceIfRegExp(self);
    if (source === null || self === RP) throw new TypeErr('replace con exec propio no permitido');
    let flags = '', plainFlags = '';   // plainFlags: without g and y
    for (let i = 0; i < flagGetters.length; i++)
      if (flagGetters[i] !== null && apply(flagGetters[i], self, [])) {
        flags += flagLetters[i];
        if (i !== 1 && i !== 7) plainFlags += flagLetters[i];
      }
    const global = apply(flagGetters[1], self, []), sticky = apply(flagGetters[7], self, []);
    const lastIndex = toLength(self.lastIndex);
    const clone = writeBack ? construct(RegExpC, [source, flags]) : new PrivateRegExp(source, flags);
    clone.lastIndex = lastIndex;
    if (writeBack && !untouched()) throw new TypeErr('replace con exec propio no permitido');
    // "(?:source)|" always matches "" at once: its result holds one entry per capture group, plus the match.
    const groups = () => {
      const counter = construct(RegExpC, ['(?:' + source + ')|', plainFlags]);
      return apply(builtinExec, counter, ['']).length - 1;
    };
    const result = run(clone, groups);
    if (writeBack) {
      if (global) self.lastIndex = 0;
      else if (sticky) self.lastIndex = clone.lastIndex;
    }
    return result;
  };
  // A capture inside a lookahead can be as long as the rest of the text at every position, and Jint's cost of
  // copying them out grows with the cube of the text: when the regex has captures, a replacement string that
  // copies them ("$1", "$<name>", "$&") is refused on texts over 1,000 characters, split and matchAll on texts
  // over 10,000 / groups characters.
  const maxReplaceInput = 1000, maxCaptureInput = 10000;
  const tooLong = () => { throw new RangeErr('texto demasiado largo para esta expresión'); };
  const replaceTooLong = (s, groups) => { if (s.length > maxReplaceInput && groups() > 0) tooLong(); };
  const capturesTooLong = (s, groups) => {
    if (s.length < 2) return;   // a regex source holds at most 5,000 groups: the limit is never under 2
    const n = groups();
    if (n > 0 && s.length > floor(maxCaptureInput / n)) tooLong();
  };
  const copiesCaptures = r => {
    for (let i = 0; i < r.length - 1; i++) {
      if (r[i] !== '$') continue;
      const c = r[i + 1];
      if (c === '&' || c === '<' || (c >= '0' && c <= '9')) return true;
    }
    return false;
  };
  const regexpReplace = RP[symbolReplace];
  defineSymbol(RP, symbolReplace, (self, a) => {
    const s = Str(a[0]), replacement = replacementFor(s, a[1]);
    return onClone(self, true, (clone, groups) => {
      if (typeof replacement === 'string' && copiesCaptures(replacement)) replaceTooLong(s, groups);
      return apply(regexpReplace, clone, [s, replacement]);
    });
  });
  const regexpSplit = RP[Symbol.split];
  defineSymbol(RP, Symbol.split, (self, a) => {
    const s = Str(a[0]), limit = a[1] === undefined ? undefined : Num(a[1]) >>> 0;
    return onClone(self, false, (clone, groups) => {
      capturesTooLong(s, groups);
      return apply(regexpSplit, clone, [s, limit]);
    });
  });

  // Built-ins whose result can be several times their input: inputs over a million characters are refused.
  const capped = s => { if (s.length > maxInput) tooBig(); return s; };
  const regexpMatch = RP[Symbol.match], regexpMatchAll = RP[Symbol.matchAll];
  defineSymbol(RP, Symbol.match, (self, a) => {
    const s = capped(Str(a[0]));
    return onClone(self, true, clone => apply(regexpMatch, clone, [s]));
  });
  defineSymbol(RP, Symbol.matchAll, (self, a) => {
    const s = capped(Str(a[0]));
    return onClone(self, false, (clone, groups) => {
      capturesTooLong(s, groups);
      return apply(regexpMatchAll, clone, [s]);
    });
  });
  for (const name of ['normalize', 'toUpperCase', 'toLowerCase', 'toLocaleUpperCase', 'toLocaleLowerCase']) {
    const original = SP[name];
    define(SP, name, (self, a) => apply(original, capped(text(self)), a));
  }
  for (const name of ['escape', 'unescape', 'encodeURI', 'encodeURIComponent', 'decodeURI', 'decodeURIComponent']) {
    const original = G[name];
    define(G, name, (self, a) => apply(original, undefined, [capped(Str(a[0]))]));
  }
  define(String, 'raw', (self, a) => {
    const raw = Obj(Obj(a[0]).raw), n = toLength(raw.length);
    let out = '';
    for (let i = 0; i < n; i++) {
      const part = Str(raw[i]);
      check(out.length + part.length);
      out += part;
      if (i + 1 === n || i + 1 >= a.length) continue;
      const sub = Str(a[i + 1]);
      check(out.length + sub.length);
      out += sub;
    }
    return out;
  });

  // RegExp sources over 10 000 characters are refused (compiling one costs far more than its size). A real
  // RegExp passes as it is (its source is internal); anything else is turned into its string once.
  const sourceIfRegExp = p => { try { return apply(sourceOf, p, []); } catch (e) { return null; } };
  const pattern = p => {
    const source = sourceIfRegExp(p), value = source !== null || p === undefined ? p : Str(p);
    if ((source !== null ? source : value === undefined ? '' : value).length > maxSource)
      throw new RangeErr('expresión regular demasiado larga (máximo ' + maxSource + ')');
    return value;
  };
  const flagsOf = f => f === undefined ? f : Str(f);
  const RegExpWrapper = function RegExp(p, f) {
    const args = [pattern(p), flagsOf(f)];
    return new.target === undefined ? apply(RegExpC, undefined, args) : construct(RegExpC, args, new.target === RegExpWrapper ? RegExpC : new.target);
  };
  defineProperty(RegExpWrapper, 'prototype', { value: RP });
  // The statics (RegExp.escape, $1…$9, lastMatch, input…) answer for the original; Symbol.species keeps its
  // getter, which returns the wrapper itself.
  for (const key of ownKeysOf(RegExpC)) {
    if (key === 'prototype' || key === 'length' || key === 'name') continue;
    const d = getOwnPropertyDescriptor(RegExpC, key);
    if (key !== Symbol.species && hasOwn(d, 'get')) {
      const get = d.get, set = d.set;
      defineProperty(RegExpWrapper, key, {
        get: get === undefined ? undefined : () => apply(get, RegExpC, []),
        set: set === undefined ? undefined : v => apply(set, RegExpC, [v]),
        enumerable: d.enumerable, configurable: true,
      });
    } else defineProperty(RegExpWrapper, key, d);
  }
  defineProperty(RP, 'constructor', { value: RegExpWrapper, writable: true, configurable: true });
  defineProperty(G, 'RegExp', { value: RegExpWrapper, writable: true, configurable: true });
  const compile = RP.compile;
  if (typeof compile === 'function') define(RP, 'compile', (self, a) => apply(compile, self, [pattern(a[0]), flagsOf(a[1])]));

  // join and toLocaleString: each element converted once, the size checked as the string grows; nested arrays
  // come back here through their own toString, a JS call that the recursion limit bounds.
  const joined = (self, sep, convert) => {
    if (self === null || self === undefined) throw new TypeErr('Array.prototype method called on null or undefined');
    const o = Obj(self), n = toLength(o.length);
    let out = '';
    for (let i = 0; i < n; i++) {
      const v = o[i], s = v === null || v === undefined ? '' : convert(v);
      check(out.length + s.length + sep.length);
      out = i > 0 ? out + sep + s : s;
    }
    return out;
  };
  define(AP, 'join', (self, a) => joined(self, a[0] === undefined ? ',' : Str(a[0]), Str));
  define(AP, 'toLocaleString', (self, a) => joined(self, ',', v => Str(apply(v.toLocaleString, v, []))));

  define(AP, 'flat', (self, a) => {
    if (self === null || self === undefined) throw new TypeErr('Array.prototype.flat called on null or undefined');
    let depth = a[0] === undefined ? 1 : Num(a[0]);
    if (depth !== depth) depth = 0;
    const out = [];
    let count = 0, levels = 1, top = { src: Obj(self), len: 0, i: 0, d: depth, next: null };
    top.len = toLength(top.src.length);
    while (top !== null) {
      if (top.i >= top.len) { top = top.next; levels--; continue; }
      const k = top.i++;
      if (!(k in top.src)) continue;
      const e = top.src[k];
      if (top.d > 0 && isArray(e)) {
        if (++levels > maxDepth) throw tooDeep();
        top = { src: e, len: toLength(e.length), i: 0, d: top.d - 1, next: top };
      } else put(out, count++, e);
    }
    return out;
  });

  // JSON.stringify as in the spec (toJSON, replacer function or list, indent), written out as it goes from an
  // explicit stack of open objects.
  const quote = s => { check(s.length * 6 + 2); return apply(nativeStringify, J, [s]); };   // "\u0001" is 6 characters
  define(J, 'stringify', (self, a) => {
    const replacer = a[1];
    let replacerFn = null, list = null;
    if (typeof replacer === 'function') replacerFn = replacer;
    else if (isArray(replacer)) {
      list = [];
      const seen = new SetC();
      for (let i = 0, n = toLength(replacer.length); i < n; i++) {
        let v = replacer[i];
        if (typeof v === 'object' && v !== null) v = unwrap(v);
        if (typeof v !== 'string' && typeof v !== 'number') continue;
        v = Str(v);
        if (!apply(setHas, seen, [v])) { apply(setAdd, seen, [v]); put(list, list.length, v); }
      }
    }
    let space = a[2], gap = '';
    if (typeof space === 'object' && space !== null) space = unwrap(space);
    if (typeof space === 'number') { const n = min(10, space >= 1 ? floor(space) : 0); for (let i = 0; i < n; i++) gap += ' '; }
    else if (typeof space === 'string') gap = space.length > 10 ? apply(slice, space, [0, 10]) : space;

    const skip = {};
    // The JSON text of holder[key], `skip` when it is left out, or the object to open.
    const resolve = (holder, key) => {
      let v = holder[key];
      if ((typeof v === 'object' && v !== null) || typeof v === 'bigint') {
        const toJSON = v.toJSON;
        if (typeof toJSON === 'function') v = apply(toJSON, v, [key]);
      }
      if (replacerFn !== null) v = apply(replacerFn, holder, [key, v]);
      if (typeof v === 'object' && v !== null) v = unwrap(v);
      if (v === null) return 'null';
      switch (typeof v) {
        case 'boolean': return v ? 'true' : 'false';
        case 'string': return quote(v);
        case 'number': return v === v && v !== Infinity && v !== -Infinity ? Str(v) : 'null';
        case 'bigint': throw new TypeErr('Do not know how to serialize a BigInt');
        case 'object': return { open: v };
        default: return skip;
      }
    };

    const open = new SetC();
    let out = '', top = null, levels = 0;
    const write = s => { check(out.length + s.length); out += s; };
    const push = o => {
      if (apply(setHas, open, [o])) throw new TypeErr('Converting circular structure to JSON');
      if (++levels > maxDepth) throw tooDeep();
      apply(setAdd, open, [o]);
      const arr = isArray(o), ks = arr ? null : (list !== null ? list : keys(o));
      const indent = (top === null ? '' : top.indent) + gap;
      top = { o, arr, ks, len: arr ? toLength(o.length) : ks.length, i: 0, first: true, indent, outer: top === null ? '' : top.indent, next: top };
      write(arr ? '[' : '{');
    };

    const first = resolve({ '': a[0] }, '');
    if (first === skip) return undefined;
    if (typeof first === 'string') return first;
    push(first.open);
    while (top !== null) {
      if (top.i >= top.len) {
        if (!top.first && gap !== '') write('\n' + top.outer);
        write(top.arr ? ']' : '}');
        apply(setDelete, open, [top.o]);
        top = top.next;
        levels--;
        continue;
      }
      const key = top.arr ? Str(top.i) : top.ks[top.i];
      top.i++;
      let r = resolve(top.o, key);
      if (r === skip) {
        if (!top.arr) continue;
        r = 'null';
      }
      write((top.first ? '' : ',') + (gap !== '' ? '\n' + top.indent : '') + (top.arr ? '' : quote(key) + (gap !== '' ? ': ' : ':')));
      top.first = false;
      if (typeof r === 'string') write(r);
      else push(r.open);
    }
    return out;
  });
})
