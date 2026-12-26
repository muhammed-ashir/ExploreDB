// Bulletproof BlazorMonaco Interop Guard:
// Prevents unhandled JS exceptions from crashing the WPF/Blazor dispatcher when
// setEventListener or getEditorHolder is called during tab switching, route changes,
// or before Monaco has fully registered.
(function installBlazorMonacoSafetyGuard() {
    function applyPatch() {
        if (!window.blazorMonaco || !window.blazorMonaco.editor) {
            setTimeout(applyPatch, 10);
            return;
        }

        const editorObj = window.blazorMonaco.editor;
        if (editorObj._safetyGuardInstalled) return;
        editorObj._safetyGuardInstalled = true;

        const origSetEventListener = editorObj.setEventListener;
        if (typeof origSetEventListener === 'function') {
            editorObj.setEventListener = function (id, eventName) {
                try {
                    const holder = (window.blazorMonaco.editors || []).find(h => h.id === id);
                    if (!holder || !holder.editor) {
                        console.warn(`[BlazorMonaco Guard] Skipping setEventListener('${eventName}') for unready editor '${id}' (registered count: ${(window.blazorMonaco.editors || []).length})`);
                        return;
                    }
                    return origSetEventListener.apply(this, arguments);
                } catch (err) {
                    console.warn(`[BlazorMonaco Guard] Suppressed error in setEventListener('${eventName}') for '${id}':`, err);
                }
            };
        }

        const origGetEditorHolder = editorObj.getEditorHolder;
        if (typeof origGetEditorHolder === 'function') {
            editorObj.getEditorHolder = function (id, silent = false) {
                const holder = (window.blazorMonaco.editors || []).find(h => h.id === id);
                if (!holder) {
                    if (silent) return null;
                    console.warn(`[BlazorMonaco Guard] getEditorHolder requested missing editor '${id}'. Suppressing throw to prevent Dispatcher crash.`);
                    return { id: id, editor: null, dotnetRef: null };
                }
                return holder;
            };
        }
    }

    applyPatch();
})();

window.isMonacoLoaded = function () {
    return typeof monaco !== 'undefined' && typeof monaco.editor !== 'undefined';
};

window.waitForMonaco = function (timeoutMs) {
    return new Promise(function (resolve) {
        if (typeof monaco !== 'undefined' && typeof monaco.editor !== 'undefined') {
            resolve(true);
            return;
        }
        var start = Date.now();
        var timer = setInterval(function () {
            if (typeof monaco !== 'undefined' && typeof monaco.editor !== 'undefined') {
                clearInterval(timer);
                resolve(true);
            } else if (Date.now() - start > (timeoutMs || 5000)) {
                clearInterval(timer);
                resolve(false);
            }
        }, 30);
    });
};

window.formatSql = (code) => {
    if (!window.sqlFormatter) {
        throw new Error("SQL Formatter is not loaded correctly.");
    }
    if (!code || !code.trim()) return code;

    var style = 'Default';
    if (window.userSettings) {
        if (window.userSettings.formattingStyle !== undefined) {
            style = window.userSettings.formattingStyle;
        } else if (window.userSettings.FormattingStyle !== undefined) {
            style = window.userSettings.FormattingStyle;
        }
    }

    if (String(style).toLowerCase() === 'collapsed') {
        return window.formatSqlCollapsed(code);
    }
    return window.formatSqlDefault(code);
};

(function initRedgateSqlFormatters() {
    var tableHintKeywords = new Set([
        'NOLOCK', 'READUNCOMMITTED', 'UPDLOCK', 'REPEATABLEREAD', 'SERIALIZABLE',
        'READCOMMITTED', 'READCOMMITTEDLOCK', 'TABLOCK', 'TABLOCKX', 'PAGLOCK',
        'ROWLOCK', 'NOWAIT', 'HOLDLOCK', 'XLOCK', 'NOEXPAND', 'FORCESEEK',
        'FORCESCAN', 'FASTFIRSTROW', 'INDEX', 'READPAST', 'SNAPSHOT',
        'KEEPIDENTITY', 'KEEPDEFAULTS', 'IGNORE_CONSTRAINTS', 'IGNORE_TRIGGERS',
        'SPATIAL_WINDOW_MAX_CELLS'
    ]);

    function getKeepInInlineSetting() {
        var keepInInline = true;
        if (window.userSettings) {
            if (window.userSettings.keepInClauseOnSingleLine !== undefined) {
                keepInInline = !!window.userSettings.keepInClauseOnSingleLine;
            } else if (window.userSettings.KeepInClauseOnSingleLine !== undefined) {
                keepInInline = !!window.userSettings.KeepInClauseOnSingleLine;
            }
        }
        return keepInInline;
    }

    function normalizeHintInner(innerText) {
        var parts = [];
        var current = '';
        var depth = 0;
        var inSingle = false;
        var inBracket = false;
        for (var i = 0; i < innerText.length; i++) {
            var ch = innerText[i];
            if (inSingle) {
                current += ch;
                if (ch === "'") {
                    if (innerText[i + 1] === "'") { current += "'"; i++; }
                    else inSingle = false;
                }
                continue;
            }
            if (inBracket) {
                current += ch;
                if (ch === ']') inBracket = false;
                continue;
            }
            if (ch === "'") { inSingle = true; current += ch; continue; }
            if (ch === '[') { inBracket = true; current += ch; continue; }
            if (ch === '(') { depth++; current += ch; continue; }
            if (ch === ')') { depth--; current += ch; continue; }
            if (ch === ',' && depth === 0) {
                var trimmed = current.trim();
                if (trimmed) parts.push(trimmed);
                current = '';
                continue;
            }
            current += ch;
        }
        if (current.trim()) parts.push(current.trim());

        var formattedParts = parts.map(function (p) {
            var clean = p.replace(/\s+/g, ' ').replace(/\(\s+/g, '(').replace(/\s+\)/g, ')');
            var firstWord = clean.match(/^([a-zA-Z_]+)/);
            if (firstWord && tableHintKeywords.has(firstWord[1].toUpperCase())) {
                clean = firstWord[1].toUpperCase() + clean.slice(firstWord[1].length);
            }
            return clean;
        });

        return 'WITH (' + formattedParts.join(', ') + ')';
    }

    function maskTableHints(sql) {
        var hints = [];
        var out = [];
        var len = sql.length;
        var inSingle = false;
        var inLineCmt = false;
        var inBlockCmt = 0;
        var inBracket = false;
        var inDouble = false;

        for (var i = 0; i < len; i++) {
            var ch = sql[i];
            var next = i + 1 < len ? sql[i + 1] : '';

            if (inLineCmt) {
                out.push(ch);
                if (ch === '\n') inLineCmt = false;
                continue;
            }
            if (inBlockCmt > 0) {
                out.push(ch);
                if (ch === '/' && next === '*') { out.push(next); blockCmtInc(); continue; }
                if (ch === '*' && next === '/') { out.push(next); inBlockCmt--; i++; continue; }
                continue;
            }
            if (inSingle) {
                out.push(ch);
                if (ch === "'") {
                    if (next === "'") { out.push(next); i++; }
                    else inSingle = false;
                }
                continue;
            }
            if (inBracket) {
                out.push(ch);
                if (ch === ']') {
                    if (next === ']') { out.push(next); i++; }
                    else inBracket = false;
                }
                continue;
            }
            if (inDouble) {
                out.push(ch);
                if (ch === '"') {
                    if (next === '"') { out.push(next); i++; }
                    else inDouble = false;
                }
                continue;
            }

            function blockCmtInc() {
                inBlockCmt++;
                i++;
            }

            if (ch === '-' && next === '-') { inLineCmt = true; out.push(ch, next); i++; continue; }
            if (ch === '/' && next === '*') { inBlockCmt = 1; out.push(ch, next); i++; continue; }
            if (ch === "'") { inSingle = true; out.push(ch); continue; }
            if (ch === '[') { inBracket = true; out.push(ch); continue; }
            if (ch === '"') { inDouble = true; out.push(ch); continue; }

            if ((ch === 'W' || ch === 'w') && (i === 0 || !/[a-zA-Z0-9_@#$\]]/.test(sql[i - 1]))) {
                var slice = sql.slice(i);
                var wm = slice.match(/^WITH\s*\(\s*([a-zA-Z_]+)/i);
                if (wm && tableHintKeywords.has(wm[1].toUpperCase())) {
                    var openParenRel = slice.indexOf('(');
                    var scanIdx = i + openParenRel;
                    var depth = 0;
                    var endIdx = -1;
                    var hInSingle = false;
                    var hInBracket = false;
                    for (var j = scanIdx; j < len; j++) {
                        var hc = sql[j];
                        if (hInSingle) {
                            if (hc === "'") {
                                if (sql[j + 1] === "'") j++;
                                else hInSingle = false;
                            }
                            continue;
                        }
                        if (hInBracket) {
                            if (hc === ']') hInBracket = false;
                            continue;
                        }
                        if (hc === "'") { hInSingle = true; continue; }
                        if (hc === '[') { hInBracket = true; continue; }
                        if (hc === '(') depth++;
                        else if (hc === ')') {
                            depth--;
                            if (depth === 0) { endIdx = j; break; }
                        }
                    }
                    if (endIdx > scanIdx) {
                        var inner = sql.slice(scanIdx + 1, endIdx);
                        hints.push(normalizeHintInner(inner));
                        out.push('__TBLHINT_' + (hints.length - 1) + '__');
                        i = endIdx;
                        continue;
                    }
                }
            }

            out.push(ch);
        }

        return { code: out.join(''), hints: hints };
    }

    function tokenizeSqlForMasking(sql) {
        var tokens = [];
        var len = sql.length;
        var i = 0;

        while (i < len) {
            var ch = sql.charAt(i);

            if (/\s/.test(ch)) {
                var wsStart = i;
                while (i < len && /\s/.test(sql.charAt(i))) i++;
                tokens.push({ type: 'ws', text: sql.slice(wsStart, i) });
                continue;
            }

            if (ch === '-' && i + 1 < len && sql.charAt(i + 1) === '-') {
                var lcStart = i;
                i += 2;
                while (i < len && sql.charAt(i) !== '\r' && sql.charAt(i) !== '\n') i++;
                tokens.push({ type: 'comment', text: sql.slice(lcStart, i) });
                continue;
            }

            if (ch === '/' && i + 1 < len && sql.charAt(i + 1) === '*') {
                var bcStart = i;
                var depth = 1;
                i += 2;
                while (i < len && depth > 0) {
                    if (sql.charAt(i) === '/' && i + 1 < len && sql.charAt(i + 1) === '*') {
                        depth++;
                        i += 2;
                    } else if (sql.charAt(i) === '*' && i + 1 < len && sql.charAt(i + 1) === '/') {
                        depth--;
                        i += 2;
                    } else {
                        i++;
                    }
                }
                tokens.push({ type: 'comment', text: sql.slice(bcStart, i) });
                continue;
            }

            if (ch === "'" || ((ch === 'N' || ch === 'n') && i + 1 < len && sql.charAt(i + 1) === "'")) {
                var strStart = i;
                if (ch !== "'") i++;
                i++;
                while (i < len) {
                    if (sql.charAt(i) === "'") {
                        if (i + 1 < len && sql.charAt(i + 1) === "'") {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.push({ type: 'string', text: sql.slice(strStart, i) });
                continue;
            }

            if (ch === '[') {
                var brStart = i;
                i++;
                while (i < len) {
                    if (sql.charAt(i) === ']') {
                        if (i + 1 < len && sql.charAt(i + 1) === ']') {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.push({ type: 'quoted', text: sql.slice(brStart, i) });
                continue;
            }

            if (ch === '"') {
                var dqStart = i;
                i++;
                while (i < len) {
                    if (sql.charAt(i) === '"') {
                        if (i + 1 < len && sql.charAt(i + 1) === '"') {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.push({ type: 'quoted', text: sql.slice(dqStart, i) });
                continue;
            }

            if ((ch === '@' || ch === '#') && i + 1 < len && /[A-Za-z0-9_@#$_]/.test(sql.charAt(i + 1))) {
                var varStart = i;
                i++;
                while (i < len && /[A-Za-z0-9_@#$_]/.test(sql.charAt(i))) i++;
                tokens.push({ type: 'var', text: sql.slice(varStart, i) });
                continue;
            }

            if (/[0-9]/.test(ch)) {
                var numStart = i;
                if (ch === '0' && i + 1 < len && (sql.charAt(i + 1) === 'x' || sql.charAt(i + 1) === 'X')) {
                    i += 2;
                    while (i < len && /[0-9A-Fa-f]/.test(sql.charAt(i))) i++;
                } else {
                    while (i < len && /[0-9]/.test(sql.charAt(i))) i++;
                    if (i < len && sql.charAt(i) === '.' && i + 1 < len && /[0-9]/.test(sql.charAt(i + 1))) {
                        i++;
                        while (i < len && /[0-9]/.test(sql.charAt(i))) i++;
                    }
                }
                tokens.push({ type: 'number', text: sql.slice(numStart, i) });
                continue;
            }

            if (/[A-Za-z_]/.test(ch)) {
                var wStart = i;
                i++;
                while (i < len && /[A-Za-z0-9_$#]/.test(sql.charAt(i))) i++;
                tokens.push({ type: 'word', text: sql.slice(wStart, i) });
                continue;
            }

            var two = i + 1 < len ? sql.slice(i, i + 2) : '';
            if (two === '::' || two === '<>' || two === '!=' || two === '<=' || two === '>=' ||
                two === '+=' || two === '-=' || two === '*=' || two === '/=' || two === '%=') {
                tokens.push({ type: 'punct', text: two });
                i += 2;
                continue;
            }

            tokens.push({ type: 'punct', text: ch });
            i++;
        }

        return tokens;
    }

    function maskContextualIdentifiers(sql) {
        if (!sql) return { code: sql, ids: [], prefix: '__XID_' };

        var prefix = '__XID_';
        while (sql.indexOf(prefix) !== -1) {
            prefix = '_X' + prefix;
        }

        var tokens = tokenizeSqlForMasking(sql);
        var sigIndices = [];
        for (var t = 0; t < tokens.length; t++) {
            if (tokens[t].type !== 'ws' && tokens[t].type !== 'comment') {
                sigIndices.push(t);
            }
        }

        var ddlObjectWords = {
            ROLE: true, TYPE: true, USER: true, SCHEMA: true, LANGUAGE: true,
            RULE: true, TRIGGER: true, INDEX: true, SEQUENCE: true, SYNONYM: true,
            TABLE: true, FUNCTION: true, PROCEDURE: true, ROUTE: true, SERVICE: true,
            QUEUE: true, LOGIN: true, CREDENTIAL: true, CERTIFICATE: true,
            CONTRACT: true, SIGNATURE: true, DATABASE: true, AGGREGATE: true,
            AUTHORIZATION: true
        };
        var ddlModifiers = {
            UNIQUE: true, CLUSTERED: true, NONCLUSTERED: true, XML: true,
            COLUMNSTORE: true, SPATIAL: true, FULLTEXT: true, PRIMARY: true,
            SECONDARY: true, SELECTIVE: true, APPLICATION: true, SERVER: true,
            DATABASE: true, EXTERNAL: true, GLOBAL: true, LOCAL: true,
            TEMPORARY: true, TEMP: true, PARTITION: true, MASTER: true,
            SYMMETRIC: true, ASYMMETRIC: true, MESSAGE: true, EVENT: true,
            AUDIT: true, RESOURCE: true, REMOTE: true, BROKER: true,
            COUNTER: true, DDL: true, LOGON: true, WORKLOAD: true,
            AVAILABILITY: true, CRYPTOGRAPHIC: true, SEARCH: true
        };
        var ddlStarterWords = {
            CREATE: true, ALTER: true, DROP: true, ENABLE: true,
            DISABLE: true, TRUNCATE: true, BACKUP: true, RESTORE: true
        };
        var setSessionOptions = {
            ROWCOUNT: true, NOCOUNT: true, CONTEXT_INFO: true, OFFSETS: true, TEXTSIZE: true
        };
        var specialAmbiguousWords = {
            SEND: true, REVERT: true, ADD: true, OPTION: true, OFFSET: true,
            WINDOW: true, VALUES: true, SET: true, COLLATE: true
        };
        var dotMaskableWords = {
            SELECT: true, FROM: true, WHERE: true, GROUP: true, ORDER: true,
            HAVING: true, JOIN: true, INNER: true, LEFT: true, RIGHT: true,
            FULL: true, CROSS: true, ON: true, UNION: true, EXCEPT: true,
            INTERSECT: true, UPDATE: true, DELETE: true, INSERT: true, INTO: true,
            CREATE: true, ALTER: true, DROP: true, MERGE: true, TRUNCATE: true,
            EXEC: true, EXECUTE: true, GRANT: true, REVOKE: true, DENY: true, WITH: true
        };
        var exprPrevWords = {
            ',': true, '.': true, '(': true, '=': true, '<>': true, '!=': true,
            '<': true, '>': true, '<=': true, '>=': true, '+': true, '-': true,
            '*': true, '/': true, '%': true,
            SELECT: true, DISTINCT: true, WHERE: true, AND: true, OR: true,
            NOT: true, ON: true, HAVING: true, IN: true, LIKE: true, BETWEEN: true,
            IS: true, AS: true, CASE: true, WHEN: true, THEN: true, ELSE: true, BY: true
        };
        var nonCollationNextWords = {
            FROM: true, WHERE: true, AND: true, OR: true, GROUP: true, ORDER: true,
            HAVING: true, JOIN: true, INNER: true, LEFT: true, RIGHT: true, FULL: true,
            CROSS: true, ON: true, UNION: true, EXCEPT: true, INTERSECT: true,
            AS: true, ASC: true, DESC: true, INTO: true, VALUES: true, SET: true,
            NULL: true, NOT: true, IS: true, IN: true, LIKE: true, BETWEEN: true,
            END: true, THEN: true, ELSE: true, WHEN: true
        };
        var bodyStartersInIf = {
            CREATE: true, ALTER: true, DROP: true, TRUNCATE: true, SELECT: true,
            INSERT: true, UPDATE: true, DELETE: true, MERGE: true, EXEC: true,
            EXECUTE: true, GRANT: true, REVOKE: true, DENY: true, BEGIN: true,
            RETURN: true, THROW: true, RAISERROR: true, PRINT: true, BREAK: true,
            CONTINUE: true, DECLARE: true, WAITFOR: true
        };

        function sigTok(idx) {
            return (idx >= 0 && idx < sigIndices.length) ? tokens[sigIndices[idx]] : null;
        }
        function sigUp(idx) {
            var tk = sigTok(idx);
            if (!tk) return '';
            return tk.type === 'word' ? tk.text.toUpperCase() : tk.text;
        }
        function sigType(idx) {
            var tk = sigTok(idx);
            return tk ? tk.type : '';
        }
        function isExprPrev(pUp) {
            return !!exprPrevWords[pUp];
        }
        function looksLikeOffsetRows(sigIdx) {
            var depth = 0;
            var limit = Math.min(sigIndices.length, sigIdx + 20);
            for (var k = sigIdx + 1; k < limit; k++) {
                var kt = tokens[sigIndices[k]];
                var ku = kt.type === 'word' ? kt.text.toUpperCase() : kt.text;
                if (kt.type === 'punct') {
                    if (ku === '(') { depth++; continue; }
                    if (ku === ')') {
                        if (depth === 0) return false;
                        depth--;
                        continue;
                    }
                    if (depth === 0 && (ku === ';' || ku === ',' || ku === '=' || ku === '<>' || ku === '!=' || ku === '<' || ku === '>' || ku === '<=' || ku === '>=')) {
                        return false;
                    }
                }
                if (depth === 0 && kt.type === 'word') {
                    if (ku === 'ROW' || ku === 'ROWS') return k > sigIdx + 1;
                    if (ku === 'FROM' || ku === 'WHERE' || ku === 'AND' || ku === 'OR' ||
                        ku === 'GROUP' || ku === 'ORDER' || ku === 'HAVING' ||
                        ku === 'ASC' || ku === 'DESC' || ku === 'UNION' ||
                        ku === 'EXCEPT' || ku === 'INTERSECT' || ku === 'INTO' ||
                        ku === 'SET' || ku === 'VALUES') {
                        return false;
                    }
                }
            }
            return false;
        }

        var ids = [];
        var scopeStack = [];
        var state = {
            stmtHead: '',
            expectStmtHead: true,
            inDdlHeader: false,
            caseDepth: 0
        };
        var lastTokenWasStmtSet = false;

        for (var s = 0; s < sigIndices.length; s++) {
            var tok = tokens[sigIndices[s]];

            if (tok.type === 'punct') {
                lastTokenWasStmtSet = false;
                if (tok.text === '(') {
                    scopeStack.push({
                        stmtHead: state.stmtHead,
                        expectStmtHead: state.expectStmtHead,
                        inDdlHeader: state.inDdlHeader,
                        caseDepth: state.caseDepth
                    });
                    state = { stmtHead: '', expectStmtHead: true, inDdlHeader: false, caseDepth: 0 };
                } else if (tok.text === ')') {
                    if (scopeStack.length > 0) {
                        state = scopeStack.pop();
                    }
                } else if (tok.text === ';') {
                    state.stmtHead = '';
                    state.expectStmtHead = true;
                    state.inDdlHeader = false;
                }
                continue;
            }

            if (tok.type !== 'word') {
                lastTokenWasStmtSet = false;
                state.inDdlHeader = false;
                state.expectStmtHead = false;
                continue;
            }

            var up = tok.text.toUpperCase();
            var prevUp = sigUp(s - 1);
            var prevType = sigType(s - 1);
            var prev2Up = sigUp(s - 2);
            var nextUp = sigUp(s + 1);
            var nextType = sigType(s + 1);
            var next2Up = sigUp(s + 2);
            var next3Up = sigUp(s + 3);
            var isStmtStart = state.expectStmtHead;
            var isAfterDot = (prevType === 'punct' && prevUp === '.');

            var shouldMask = false;
            var maskAsUpper = false;
            var isRealDdlHit = false;
            var isStmtLevelSet = false;

            if (isAfterDot) {
                if (ddlObjectWords[up] || setSessionOptions[up] || specialAmbiguousWords[up] || dotMaskableWords[up]) {
                    shouldMask = true;
                }
            } else if (ddlObjectWords[up]) {
                var isRealDdlWord =
                    !!ddlStarterWords[prevUp] ||
                    state.inDdlHeader ||
                    (nextType === 'punct' && nextUp === '::') ||
                    (up === 'TABLE' && (prevUp === 'RETURNS' || (prevUp === 'AS' && nextUp === '(') || (prevType === 'var' && nextUp === '('))) ||
                    (up === 'USER' && prevUp === 'AS' && (prev2Up === 'EXECUTE' || prev2Up === 'EXEC')) ||
                    (up === 'LANGUAGE' && prevUp === 'SET' && lastTokenWasStmtSet) ||
                    (up === 'DATABASE' && (state.stmtHead === 'CREATE' || state.stmtHead === 'ALTER') && prevUp === 'ON' && (nextUp === 'FOR' || nextUp === 'AFTER' || nextUp === 'INSTEAD' || nextUp === 'WITH')) ||
                    (up === 'AUTHORIZATION' && (state.stmtHead === 'CREATE' || state.stmtHead === 'ALTER') && scopeStack.length === 0 && nextUp !== '=' && prevUp !== ',') ||
                    (up === 'SIGNATURE' && (prevUp === 'ADD' || prevUp === 'DROP' || prevUp === 'COUNTER')) ||
                    (up === 'CERTIFICATE' && prevUp === 'BY' && prev2Up !== 'GROUP' && prev2Up !== 'ORDER' && nextType === 'word' && nextUp !== 'ASC' && nextUp !== 'DESC' && nextUp !== 'FROM' && nextUp !== 'WHERE' && nextUp !== 'AND' && nextUp !== 'OR' && nextUp !== 'GROUP' && nextUp !== 'ORDER' && nextUp !== 'HAVING') ||
                    (up === 'SERVICE' && prevUp === 'TO' && nextType === 'string') ||
                    (up === 'INDEX' && prevUp === ',' && scopeStack.length > 0 && scopeStack[scopeStack.length - 1].stmtHead === 'CREATE' && nextType === 'word' && (next2Up === '(' || next2Up === 'CLUSTERED' || next2Up === 'NONCLUSTERED'));

                isRealDdlHit = isRealDdlWord;
                if (!isRealDdlWord) {
                    shouldMask = true;
                } else if (up !== 'PROCEDURE' && !(up === 'TABLE' && (ddlStarterWords[prevUp] || state.inDdlHeader))) {
                    shouldMask = true;
                    maskAsUpper = true;
                }
            } else if (setSessionOptions[up]) {
                if (lastTokenWasStmtSet && nextUp !== '=') {
                    shouldMask = true;
                    maskAsUpper = true;
                } else {
                    shouldMask = true;
                }
            } else if (up === 'SET') {
                var isDmlSet = (state.stmtHead === 'UPDATE' || state.stmtHead === 'MERGE') &&
                    prevUp !== 'SET' && !isExprPrev(prevUp) &&
                    nextUp !== '=' && nextUp !== ',' && nextUp !== 'FROM' && nextUp !== ')' && nextUp !== '';
                var isTopStmtSet = isStmtStart &&
                    nextUp !== '=' && nextUp !== ',' && nextUp !== 'FROM' && nextUp !== ')' && nextUp !== '';
                var isCondStmtSet = (state.stmtHead === 'IF' || state.stmtHead === 'WHILE') &&
                    state.caseDepth === 0 && !isExprPrev(prevUp) &&
                    (nextType === 'var' || (nextType === 'word' && next2Up !== '=' && next2Up !== ',' && next2Up !== 'FROM' && next2Up !== 'AND' && next2Up !== 'OR' && next2Up !== ')' && next2Up !== ''));

                if (isTopStmtSet || isCondStmtSet) {
                    isStmtLevelSet = true;
                } else if (!isDmlSet) {
                    shouldMask = true;
                }
            } else if (up === 'VALUES') {
                if (nextUp !== '(') {
                    shouldMask = true;
                }
            } else if (up === 'ADD') {
                var isRealAdd = !isExprPrev(prevUp) &&
                    nextUp !== '=' && nextUp !== ',' && nextUp !== 'FROM' &&
                    (state.stmtHead === 'ALTER' || (isStmtStart && (nextUp === 'SIGNATURE' || (nextUp === 'COUNTER' && next2Up === 'SIGNATURE'))));
                if (!isRealAdd) {
                    shouldMask = true;
                }
            } else if (up === 'OPTION') {
                var isRealOption = (nextUp === '(' && !isExprPrev(prevUp)) || prevUp === 'GRANT';
                if (!isRealOption) {
                    shouldMask = true;
                }
            } else if (up === 'OFFSET') {
                if (isExprPrev(prevUp) || !looksLikeOffsetRows(s)) {
                    shouldMask = true;
                }
            } else if (up === 'WINDOW') {
                var isRealWindow = !isExprPrev(prevUp) && (nextType === 'word' || nextType === 'quoted') && next2Up === 'AS' && next3Up === '(';
                if (!isRealWindow) {
                    shouldMask = true;
                }
            } else if (up === 'SEND') {
                var isRealSend = (isStmtStart || ((state.stmtHead === 'IF' || state.stmtHead === 'WHILE') && state.caseDepth === 0)) &&
                    nextUp === 'ON' && next2Up === 'CONVERSATION';
                if (!isRealSend) {
                    shouldMask = true;
                }
            } else if (up === 'REVERT') {
                var isRealRevert = isStmtStart &&
                    (nextUp === '' || nextUp === ';' || nextUp === 'END' || nextUp === 'ELSE' || nextUp === 'WITH');
                if (!isRealRevert) {
                    shouldMask = true;
                }
            } else if (up === 'COLLATE') {
                var isRealCollate = !isExprPrev(prevUp) && prevUp !== '' && prevUp !== ';' &&
                    nextType === 'word' && !nonCollationNextWords[nextUp];
                if (!isRealCollate) {
                    shouldMask = true;
                }
            }

            if (shouldMask) {
                var maskToken = prefix + ids.length + '__';
                ids.push(maskAsUpper ? up : tok.text);
                tok.text = maskToken;
            }

            lastTokenWasStmtSet = (up === 'SET' && !shouldMask && isStmtLevelSet);

            if (up === 'CASE') {
                state.caseDepth++;
            } else if (up === 'END') {
                if (state.caseDepth > 0) {
                    state.caseDepth--;
                } else {
                    state.stmtHead = '';
                    state.expectStmtHead = true;
                    state.inDdlHeader = false;
                    continue;
                }
            }

            if (ddlStarterWords[up] && (isStmtStart || (prevUp === 'OR' && state.stmtHead === 'CREATE') || ((state.stmtHead === 'IF' || state.stmtHead === 'WHILE') && state.caseDepth === 0 && !isExprPrev(prevUp)))) {
                state.stmtHead = up;
                state.inDdlHeader = true;
                state.expectStmtHead = false;
                continue;
            }

            if (state.inDdlHeader) {
                if (ddlObjectWords[up] && isRealDdlHit) {
                    state.inDdlHeader = false;
                } else if (!ddlModifiers[up] && !(up === 'OR' && prevUp === 'CREATE')) {
                    state.inDdlHeader = false;
                }
            }

            if (isStmtStart) {
                if (up === 'BEGIN' && nextUp !== 'TRAN' && nextUp !== 'TRANSACTION' && nextUp !== 'DISTRIBUTED' && nextUp !== 'DIALOG' && nextUp !== 'CONVERSATION' && nextUp !== 'ATOMIC') {
                    state.stmtHead = 'BEGIN';
                    state.expectStmtHead = true;
                } else if ((up === 'TRY' || up === 'CATCH') && prevUp === 'BEGIN') {
                    state.expectStmtHead = true;
                } else {
                    state.stmtHead = up;
                    state.expectStmtHead = false;
                }
            } else if (up === 'ELSE' && state.caseDepth === 0) {
                state.stmtHead = '';
                state.expectStmtHead = true;
                state.inDdlHeader = false;
            } else if (state.stmtHead === 'WITH' && (up === 'SELECT' || up === 'INSERT' || up === 'UPDATE' || up === 'DELETE' || up === 'MERGE')) {
                state.stmtHead = up;
                state.expectStmtHead = false;
            } else if ((state.stmtHead === 'CREATE' || state.stmtHead === 'ALTER') && up === 'AS' && nextUp !== 'TABLE') {
                state.stmtHead = '';
                state.expectStmtHead = true;
                state.inDdlHeader = false;
            } else if ((state.stmtHead === 'IF' || state.stmtHead === 'WHILE') && state.caseDepth === 0 && !isExprPrev(prevUp) && (bodyStartersInIf[up] || (up === 'SET' && !shouldMask))) {
                if (up === 'BEGIN' && nextUp !== 'TRAN' && nextUp !== 'TRANSACTION' && nextUp !== 'DISTRIBUTED' && nextUp !== 'DIALOG' && nextUp !== 'CONVERSATION') {
                    state.stmtHead = 'BEGIN';
                    state.expectStmtHead = true;
                } else {
                    state.stmtHead = up;
                    state.expectStmtHead = false;
                }
            } else if (up === 'GO' && (prevUp === '' || prevUp === ';')) {
                state.stmtHead = '';
                state.expectStmtHead = true;
            } else {
                state.expectStmtHead = false;
            }
        }

        var outParts = [];
        for (var o = 0; o < tokens.length; o++) {
            outParts.push(tokens[o].text);
        }
        return { code: outParts.join(''), ids: ids, prefix: prefix };
    }

    function unmaskContextualIdentifiers(text, maskedIds) {
        if (!maskedIds || !maskedIds.ids || maskedIds.ids.length === 0 || !text) return text;
        var rx = new RegExp(maskedIds.prefix + '(\\d+)__', 'g');
        return text.replace(rx, function (match, idxStr) {
            var idx = parseInt(idxStr, 10);
            return (idx >= 0 && idx < maskedIds.ids.length) ? maskedIds.ids[idx] : match;
        });
    }

    function unmaskTableHints(text, hints) {
        if (!hints || hints.length === 0 || !text) return text;
        for (var h = 0; h < hints.length; h++) {
            text = text.replace(new RegExp('__TBLHINT_' + h + '__', 'g'), hints[h]);
        }
        return text;
    }

    function splitSqlItemsRespectingParens(text) {
        var items = [];
        var current = '';
        var inQuote = false;
        var inBracket = false;
        var inDouble = false;
        var parenDepth = 0;
        for (var idx = 0; idx < text.length; idx++) {
            var ch = text[idx];
            if (inQuote) {
                current += ch;
                if (ch === "'") {
                    if (text[idx + 1] === "'") { current += "'"; idx++; }
                    else inQuote = false;
                }
                continue;
            }
            if (inBracket) {
                current += ch;
                if (ch === ']') {
                    if (text[idx + 1] === ']') { current += ']'; idx++; }
                    else inBracket = false;
                }
                continue;
            }
            if (inDouble) {
                current += ch;
                if (ch === '"') {
                    if (text[idx + 1] === '"') { current += '"'; idx++; }
                    else inDouble = false;
                }
                continue;
            }
            if (ch === "'") { inQuote = true; current += ch; continue; }
            if (ch === '[') { inBracket = true; current += ch; continue; }
            if (ch === '"') { inDouble = true; current += ch; continue; }
            if (ch === '(') { parenDepth++; current += ch; continue; }
            if (ch === ')') { parenDepth--; current += ch; continue; }
            if (ch === ',' && parenDepth === 0) {
                var trimmed = current.trim();
                if (trimmed) items.push(trimmed);
                current = '';
                continue;
            }
            current += ch;
        }
        var lastTrimmed = current.trim();
        if (lastTrimmed) items.push(lastTrimmed);
        return items;
    }

    function hasDisallowedInContent(text) {
        var inQuote = false;
        var inBracket = false;
        var inDouble = false;
        var len = text.length;
        for (var i = 0; i < len; i++) {
            var ch = text[i];
            var next = i + 1 < len ? text[i + 1] : '';
            if (inQuote) {
                if (ch === "'") {
                    if (next === "'") i++;
                    else inQuote = false;
                }
                continue;
            }
            if (inBracket) {
                if (ch === ']') {
                    if (next === ']') i++;
                    else inBracket = false;
                }
                continue;
            }
            if (inDouble) {
                if (ch === '"') {
                    if (next === '"') i++;
                    else inDouble = false;
                }
                continue;
            }
            if (ch === "'") { inQuote = true; continue; }
            if (ch === '[') { inBracket = true; continue; }
            if (ch === '"') { inDouble = true; continue; }
            if (ch === '-' && next === '-') return true;
            if (ch === '/' && next === '*') return true;

            if (/[a-zA-Z]/.test(ch) && (i === 0 || !/[a-zA-Z0-9_@#$\]"]/.test(text[i - 1]))) {
                var m = text.slice(i).match(/^(?:SELECT|WITH|VALUES|CASE|EXEC|EXECUTE)\b/i);
                if (m) return true;
            }
        }
        return false;
    }

    function findBalancedInClauseSpan(linesToWrap, startIdx) {
        var openLine = linesToWrap[startIdx];
        var inQuote = false;
        var inBracket = false;
        var inDouble = false;
        var inBlockComment = false;
        var openLen = openLine.length;

        for (var i = 0; i < openLen; i++) {
            var ch = openLine[i];
            var next = i + 1 < openLen ? openLine[i + 1] : '';
            if (inBlockComment) {
                if (ch === '*' && next === '/') { inBlockComment = false; i++; }
                continue;
            }
            if (inQuote) {
                if (ch === "'") { if (next === "'") i++; else inQuote = false; }
                continue;
            }
            if (inBracket) {
                if (ch === ']') { if (next === ']') i++; else inBracket = false; }
                continue;
            }
            if (inDouble) {
                if (ch === '"') { if (next === '"') i++; else inDouble = false; }
                continue;
            }
            if (ch === '-' && next === '-') break;
            if (ch === '/' && next === '*') { inBlockComment = true; i++; continue; }
            if (ch === "'") { inQuote = true; continue; }
            if (ch === '[') { inBracket = true; continue; }
            if (ch === '"') { inDouble = true; continue; }

            if (i === 0 || !/[a-zA-Z0-9_@#$\]"]/.test(openLine[i - 1])) {
                var sub = openLine.slice(i);
                var m = sub.match(/^(?:NOT\s+)?IN\s*\(/i);
                if (m) {
                    var openParenCol = i + m[0].length - 1;
                    var depth = 0;
                    var q2 = false;
                    var b2 = false;
                    var d2 = false;
                    var bc2 = false;

                    for (var ln = startIdx; ln < linesToWrap.length; ln++) {
                        var curLn = linesToWrap[ln];
                        var curLen = curLn.length;
                        var startCol = (ln === startIdx) ? openParenCol : 0;

                        for (var j = startCol; j < curLen; j++) {
                            var c2 = curLn[j];
                            var n2 = j + 1 < curLen ? curLn[j + 1] : '';
                            if (bc2) {
                                if (c2 === '*' && n2 === '/') { bc2 = false; j++; }
                                continue;
                            }
                            if (q2) {
                                if (c2 === "'") { if (n2 === "'") j++; else q2 = false; }
                                continue;
                            }
                            if (b2) {
                                if (c2 === ']') { if (n2 === ']') j++; else b2 = false; }
                                continue;
                            }
                            if (d2) {
                                if (c2 === '"') { if (n2 === '"') j++; else d2 = false; }
                                continue;
                            }
                            if (c2 === '-' && n2 === '-') {
                                return null;
                            }
                            if (c2 === '/' && n2 === '*') {
                                return null;
                            }
                            if (c2 === "'") { q2 = true; continue; }
                            if (c2 === '[') { b2 = true; continue; }
                            if (c2 === '"') { d2 = true; continue; }
                            if (c2 === '(') depth++;
                            else if (c2 === ')') {
                                depth--;
                                if (depth === 0) {
                                    var prefix = openLine.slice(0, openParenCol);
                                    var suffix = curLn.slice(j + 1);
                                    var innerText;
                                    if (ln === startIdx) {
                                        innerText = curLn.slice(openParenCol + 1, j);
                                    } else {
                                        var midParts = [openLine.slice(openParenCol + 1)];
                                        for (var ml = startIdx + 1; ml < ln; ml++) {
                                            midParts.push(linesToWrap[ml]);
                                        }
                                        midParts.push(curLn.slice(0, j));
                                        innerText = midParts.join('\n');
                                    }
                                    if (hasDisallowedInContent(innerText)) {
                                        return null;
                                    }
                                    return {
                                        prefix: prefix,
                                        inner: innerText,
                                        suffix: suffix,
                                        endLineIdx: ln
                                    };
                                }
                            }
                        }
                    }
                    return null;
                }
            }
        }
        return null;
    }

    function wrapAndFormatInClauses(linesToWrap, keepInInline) {
        var maxLineLength = 110;
        var out = [];

        for (var lineIdx = 0; lineIdx < linesToWrap.length; lineIdx++) {
            var curLineText = linesToWrap[lineIdx];
            var found = findBalancedInClauseSpan(linesToWrap, lineIdx);
            if (!found) {
                out.push(curLineText);
                continue;
            }

            var items = splitSqlItemsRespectingParens(found.inner);
            var hasMultiLineItem = false;
            for (var ic = 0; ic < items.length; ic++) {
                if (/[\r\n]/.test(items[ic])) {
                    hasMultiLineItem = true;
                    break;
                }
            }
            if (hasMultiLineItem) {
                for (var rawIdx = lineIdx; rawIdx <= found.endLineIdx; rawIdx++) {
                    out.push(linesToWrap[rawIdx]);
                }
                lineIdx = found.endLineIdx;
                continue;
            }

            if (items.length <= 1) {
                out.push(found.prefix.trimEnd() + ' (' + (items.length === 1 ? items[0] : found.inner.trim()) + ')' + found.suffix);
                lineIdx = found.endLineIdx;
                continue;
            }

            var baseLineIndent = (curLineText.match(/^\s*/) || [''])[0];
            if (!keepInInline) {
                out.push(found.prefix.trimEnd() + ' (');
                var multiIndent = baseLineIndent + '    ';
                for (var mi = 0; mi < items.length; mi++) {
                    out.push(multiIndent + items[mi] + (mi < items.length - 1 ? ',' : ''));
                }
                out.push(baseLineIndent + ')' + found.suffix);
                lineIdx = found.endLineIdx;
                continue;
            }

            var singleLine = found.prefix.trimEnd() + ' (' + items.join(', ') + ')' + found.suffix;
            if (singleLine.length <= maxLineLength) {
                out.push(singleLine);
                lineIdx = found.endLineIdx;
                continue;
            }

            // Redgate-aligned multi-line IN wrapping: space after '(', wrapped lines aligned under first item, ')' aligned under '('
            var header = found.prefix.trimEnd() + ' (';
            var openParenIndex = header.lastIndexOf('(');
            var itemIndent = ' '.repeat(openParenIndex + 2);
            var closeIndent = ' '.repeat(openParenIndex);
            var curWrappedLine = header + ' ' + items[0] + ',';

            for (var k = 1; k < items.length; k++) {
                var itm = items[k];
                var isLast = (k === items.length - 1);
                var itmWithSep = isLast ? itm : (itm + ',');
                var testLine = curWrappedLine + ' ' + itmWithSep;

                if (testLine.length <= maxLineLength) {
                    curWrappedLine = testLine;
                } else {
                    out.push(curWrappedLine);
                    curWrappedLine = itemIndent + itmWithSep;
                }
            }

            out.push(curWrappedLine);
            out.push(closeIndent + ')' + found.suffix);
            lineIdx = found.endLineIdx;
        }

        return out;
    }

    function countTopLevelParensAndCase(lineText) {
        var inSingle = false;
        var inBracket = false;
        var inDouble = false;
        var inBlock = false;
        var parenDelta = 0;
        var caseOpens = 0;
        var endTokens = 0;
        var hasTrailingLineComment = false;
        var len = lineText.length;

        for (var i = 0; i < len; i++) {
            var ch = lineText[i];
            var next = i + 1 < len ? lineText[i + 1] : '';

            if (inBlock) {
                if (ch === '*' && next === '/') { inBlock = false; i++; }
                continue;
            }
            if (inSingle) {
                if (ch === "'") { if (next === "'") i++; else inSingle = false; }
                continue;
            }
            if (inBracket) {
                if (ch === ']') { if (next === ']') i++; else inBracket = false; }
                continue;
            }
            if (inDouble) {
                if (ch === '"') { if (next === '"') i++; else inDouble = false; }
                continue;
            }

            if (ch === '-' && next === '-') {
                hasTrailingLineComment = true;
                break;
            }
            if (ch === '/' && next === '*') { inBlock = true; i++; continue; }
            if (ch === "'") { inSingle = true; continue; }
            if (ch === '[') { inBracket = true; continue; }
            if (ch === '"') { inDouble = true; continue; }

            if (ch === '(') { parenDelta++; continue; }
            if (ch === ')') { parenDelta--; continue; }

            if (/[a-zA-Z_]/.test(ch) && (i === 0 || !/[a-zA-Z0-9_@#$\]]/.test(lineText[i - 1]))) {
                var wm = lineText.slice(i).match(/^[a-zA-Z_]+/);
                if (wm) {
                    var wUpper = wm[0].toUpperCase();
                    if (wUpper === 'CASE') caseOpens++;
                    else if (wUpper === 'END') endTokens++;
                    i += wm[0].length - 1;
                }
            }
        }

        return {
            parenDelta: parenDelta,
            caseOpens: caseOpens,
            endTokens: endTokens,
            hasTrailingLineComment: hasTrailingLineComment
        };
    }

    function findTopLevelOnIndex(lineText) {
        var inSingle = false;
        var inBracket = false;
        var inDouble = false;
        var inBlock = false;
        var parenDepth = 0;
        var len = lineText.length;

        for (var i = 0; i < len; i++) {
            var ch = lineText[i];
            var next = i + 1 < len ? lineText[i + 1] : '';

            if (inBlock) {
                if (ch === '*' && next === '/') { inBlock = false; i++; }
                continue;
            }
            if (inSingle) {
                if (ch === "'") { if (next === "'") i++; else inSingle = false; }
                continue;
            }
            if (inBracket) {
                if (ch === ']') { if (next === ']') i++; else inBracket = false; }
                continue;
            }
            if (inDouble) {
                if (ch === '"') { if (next === '"') i++; else inDouble = false; }
                continue;
            }

            if (ch === '-' && next === '-') break;
            if (ch === '/' && next === '*') { inBlock = true; i++; continue; }
            if (ch === "'") { inSingle = true; continue; }
            if (ch === '[') { inBracket = true; continue; }
            if (ch === '"') { inDouble = true; continue; }
            if (ch === '(') { parenDepth++; continue; }
            if (ch === ')') { parenDepth--; continue; }

            if (parenDepth === 0 && (ch === 'O' || ch === 'o') && i > 0 && /\s/.test(lineText[i - 1])) {
                if (/^ON(?=\s|\()/i.test(lineText.slice(i))) {
                    return i;
                }
            }
        }
        return -1;
    }

    function findTopLevelAsBeginSpan(lineText) {
        var len = lineText.length;
        var inSq = false, inBr = false, inDq = false, inBc = false;
        for (var i = 0; i < len; i++) {
            var ch = lineText.charAt(i);
            if (inBc) {
                if (ch === '*' && i + 1 < len && lineText.charAt(i + 1) === '/') { inBc = false; i++; }
                continue;
            }
            if (inSq) {
                if (ch === "'") {
                    if (i + 1 < len && lineText.charAt(i + 1) === "'") { i++; continue; }
                    inSq = false;
                }
                continue;
            }
            if (inBr) {
                if (ch === ']') {
                    if (i + 1 < len && lineText.charAt(i + 1) === ']') { i++; continue; }
                    inBr = false;
                }
                continue;
            }
            if (inDq) {
                if (ch === '"') {
                    if (i + 1 < len && lineText.charAt(i + 1) === '"') { i++; continue; }
                    inDq = false;
                }
                continue;
            }
            if (ch === '-' && i + 1 < len && lineText.charAt(i + 1) === '-') break;
            if (ch === '/' && i + 1 < len && lineText.charAt(i + 1) === '*') { inBc = true; i++; continue; }
            if (ch === "'") { inSq = true; continue; }
            if (ch === '[') { inBr = true; continue; }
            if (ch === '"') { inDq = true; continue; }

            if ((ch === 'A' || ch === 'a') && (i === 0 || /\s|\)/.test(lineText.charAt(i - 1)))) {
                var slice = lineText.slice(i);
                var m = slice.match(/^AS\s+BEGIN(?=\s|$|--|\/\*|;)/i);
                if (m) {
                    var before = lineText.slice(0, i).trim();
                    if (!/\b(?:EXECUTE|EXEC)$/i.test(before)) {
                        return { start: i, end: i + m[0].length };
                    }
                }
            }
        }
        return null;
    }

    function preNormalizeProceduralAndCteLines(lines) {
        // 1. Split procedural BEGIN / ELSE / AS BEGIN glued onto headers or closing parens
        var procSplit = [];
        for (var i = 0; i < lines.length; i++) {
            var raw = lines[i];
            var tr = raw.trim();
            if (!tr) {
                procSplit.push(raw);
                continue;
            }
            var indent = (raw.match(/^\s*/) || [''])[0];

            var asBeginSpan = findTopLevelAsBeginSpan(raw);
            if (asBeginSpan) {
                var beforeAs = raw.slice(0, asBeginSpan.start).trim();
                var afterBegin = raw.slice(asBeginSpan.end).trim();
                var asIndent = indent;
                for (var back = procSplit.length - 1; back >= 0 && back >= procSplit.length - 25; back--) {
                    var bRaw = procSplit[back];
                    var bTrim = bRaw.trim();
                    if (!bTrim) continue;
                    var bLead = (bRaw.match(/^\s*/) || [''])[0];
                    if (/^(?:CREATE|ALTER)\b/i.test(bTrim) && bLead.length < indent.length) {
                        asIndent = bLead;
                        break;
                    }
                }
                if (beforeAs) {
                    procSplit.push(indent + beforeAs);
                }
                procSplit.push(asIndent + 'AS');
                if (afterBegin) {
                    var tryCatchTrail = afterBegin.match(/^(TRY|CATCH)(?:\s+(.*))?$/i);
                    if (tryCatchTrail) {
                        var tcAfter = tryCatchTrail[2] ? tryCatchTrail[2].trim() : '';
                        if (tcAfter && /^--|^\/\*/.test(tcAfter)) {
                            procSplit.push(asIndent + 'BEGIN ' + tryCatchTrail[1].toUpperCase() + ' ' + tcAfter);
                        } else {
                            procSplit.push(asIndent + 'BEGIN ' + tryCatchTrail[1].toUpperCase());
                            if (tcAfter) procSplit.push(asIndent + tcAfter);
                        }
                    } else if (/^--|^\/\*/.test(afterBegin)) {
                        procSplit.push(asIndent + 'BEGIN ' + afterBegin);
                    } else {
                        procSplit.push(asIndent + 'BEGIN');
                        procSplit.push(asIndent + afterBegin);
                    }
                } else {
                    procSplit.push(asIndent + 'BEGIN');
                }
                continue;
            }

            var tryCatchInlineMatch = tr.match(/^(BEGIN|END)\s+(TRY|CATCH)(?:\s+(?!;|--|\/\*)(.+))?$/i);
            if (tryCatchInlineMatch) {
                var tcHeader = tryCatchInlineMatch[1].toUpperCase() + ' ' + tryCatchInlineMatch[2].toUpperCase();
                var tcTrail = tryCatchInlineMatch[3] ? tryCatchInlineMatch[3].trim() : '';
                if (!tcTrail && /;$/.test(tr)) {
                    tcHeader += ';';
                }
                procSplit.push(indent + tcHeader);
                if (tcTrail) {
                    procSplit.push(indent + tcTrail);
                }
                continue;
            }

            var endElseBeginMatch = tr.match(/^END\s+ELSE\s+BEGIN(?:\s+(.*))?$/i);
            if (endElseBeginMatch) {
                procSplit.push(indent + 'END');
                procSplit.push(indent + 'ELSE');
                procSplit.push(indent + 'BEGIN');
                if (endElseBeginMatch[1] && endElseBeginMatch[1].trim()) {
                    procSplit.push(indent + endElseBeginMatch[1].trim());
                }
                continue;
            }

            var endElseMatch = tr.match(/^END\s+ELSE(?:\s+(.*))?$/i);
            if (endElseMatch) {
                procSplit.push(indent + 'END');
                procSplit.push(indent + 'ELSE');
                if (endElseMatch[1] && endElseMatch[1].trim()) {
                    procSplit.push(indent + endElseMatch[1].trim());
                }
                continue;
            }

            var parenBeginMatch = tr.match(/^(\).*?)\s+BEGIN(?:\s+(.*))?$/i);
            if (parenBeginMatch) {
                procSplit.push(indent + parenBeginMatch[1].trimEnd());
                procSplit.push(indent + 'BEGIN');
                if (parenBeginMatch[2] && parenBeginMatch[2].trim()) {
                    procSplit.push(indent + parenBeginMatch[2].trim());
                }
                continue;
            }

            var beginInlineMatch = tr.match(/^BEGIN\s+(.+)$/i);
            if (beginInlineMatch && !/^(?:TRAN|TRANSACTION|TRY|CATCH|DISTRIBUTED|DIALOG|CONVERSATION|--|\/\*)/i.test(beginInlineMatch[1])) {
                procSplit.push(indent + 'BEGIN');
                procSplit.push(indent + beginInlineMatch[1].trim());
                continue;
            }

            var elseBeginMatch = tr.match(/^ELSE\s+BEGIN(?:\s+(.*))?$/i);
            if (elseBeginMatch) {
                procSplit.push(indent + 'ELSE');
                procSplit.push(indent + 'BEGIN');
                if (elseBeginMatch[1] && elseBeginMatch[1].trim()) {
                    procSplit.push(indent + elseBeginMatch[1].trim());
                }
                continue;
            }

            procSplit.push(raw);
        }

        // 2. Remove unnecessary blank lines inside a single block (especially right before END/ELSE)
        var compactedBlanks = [];
        for (var j = 0; j < procSplit.length; j++) {
            if (!procSplit[j].trim()) continue;
            compactedBlanks.push(procSplit[j]);
        }

        // 3. Merge WITH\n    cteName AS ( into WITH cteName AS ( and unindent CTE wrapper by 4
        var cteNormalized = [];
        for (var c = 0; c < compactedBlanks.length; c++) {
            var cur = compactedBlanks[c];
            var curTrim = cur.trim();
            var curIndent = (cur.match(/^\s*/) || [''])[0];
            if (curTrim.toUpperCase() === 'WITH' && c + 1 < compactedBlanks.length) {
                var nextLine = compactedBlanks[c + 1];
                var nextTrim = nextLine.trim();
                var nextIndentLen = (nextLine.match(/^\s*/) || [''])[0].length;
                if (nextIndentLen === curIndent.length + 4 && /^[a-zA-Z0-9_\[\]"]+(?:\s*\([^)]*\))?\s+AS\s*\(/i.test(nextTrim)) {
                    cteNormalized.push(curIndent + 'WITH ' + nextTrim);
                    var pDepth = countTopLevelParensAndCase(nextTrim).parenDelta;
                    var k = c + 2;
                    while (k < compactedBlanks.length) {
                        var cLine = compactedBlanks[k];
                        var cIndentLen = (cLine.match(/^\s*/) || [''])[0].length;
                        var cTrim = cLine.trim();
                        if (pDepth === 0 && !/^(?:,|\)\s*,)/.test(cTrim) && !/^[a-zA-Z0-9_\[\]"]+(?:\s*\([^)]*\))?\s+AS\s*\(/i.test(cTrim)) {
                            break;
                        }
                        var shifted = cIndentLen >= 4 ? cLine.slice(4) : cTrim;
                        cteNormalized.push(shifted);
                        pDepth += countTopLevelParensAndCase(cTrim).parenDelta;
                        k++;
                        if (pDepth <= 0 && cTrim === ')') {
                            break;
                        }
                    }
                    c = k - 1;
                    continue;
                }
            }
            cteNormalized.push(cur);
        }

        return cteNormalized;
    }

    function collapseCompactOverClauses(lines) {
        var out = [];
        for (var i = 0; i < lines.length; i++) {
            var line = lines[i];
            var tr = line.trim();
            var leadLen = (line.match(/^\s*/) || [''])[0].length;

            if (/\bOVER\s*\($/i.test(tr) && i + 1 < lines.length) {
                var depth = 1;
                var endIdx = -1;
                var innerParts = [];
                var hasUnsafeComment = false;
                for (var j = i + 1; j < lines.length; j++) {
                    var jl = lines[j];
                    var jt = jl.trim();
                    if (/--/.test(jt) || /\/\*/.test(jt)) {
                        hasUnsafeComment = true;
                        break;
                    }
                    var stats = countTopLevelParensAndCase(jt);
                    depth += stats.parenDelta;
                    if (depth <= 0 && /^\)/.test(jt)) {
                        endIdx = j;
                        break;
                    }
                    innerParts.push(jt);
                }

                if (!hasUnsafeComment && endIdx > i) {
                    var collapsed = line + innerParts.join(' ').replace(/\(\s+/g, '(').replace(/\s+\)/g, ')').replace(/\s*,\s*/g, ', ') + lines[endIdx].trim();
                    if (collapsed.length <= 105 && innerParts.join(' ').length <= 75) {
                        out.push(collapsed);
                        i = endIdx;
                        continue;
                    }
                }
            }
            out.push(line);
        }
        return out;
    }

    function shiftLinesBy(linesArr, delta) {
        if (!delta) return linesArr.slice();
        return linesArr.map(function (ln) {
            if (!ln.trim()) return '';
            if (delta > 0) return ' '.repeat(delta) + ln;
            var lead = (ln.match(/^\s*/) || [''])[0].length;
            return ln.slice(Math.min(lead, -delta));
        });
    }

    function formatRedgateScope(scopeLines, baseIndent) {
        var result = [];
        var len = scopeLines.length;

        function indentOf(ln) {
            return (ln.match(/^\s*/) || [''])[0].length;
        }

        function collectChildSlice(afterIdx, parentIndent) {
            var children = [];
            var j = afterIdx + 1;
            while (j < len) {
                var ln = scopeLines[j];
                if (!ln.trim()) {
                    j++;
                    continue;
                }
                if (indentOf(ln) <= parentIndent) {
                    break;
                }
                children.push(ln);
                j++;
            }
            return { children: children, nextIdx: j - 1 };
        }

        function collectBalancedFromChildren(arr, startPos) {
            var slice = [arr[startPos]];
            var depth = countTopLevelParensAndCase(arr[startPos].trim()).parenDelta;
            var k = startPos + 1;
            while (k < arr.length && depth > 0) {
                slice.push(arr[k]);
                depth += countTopLevelParensAndCase(arr[k].trim()).parenDelta;
                k++;
            }
            return { block: slice, nextPos: k };
        }

        for (var i = 0; i < len; i++) {
            var raw = scopeLines[i];
            var tr = raw.trim();
            if (!tr) continue;

            var leadLen = indentOf(raw);
            var indentStr = ' '.repeat(leadLen);
            var upper = tr.toUpperCase();

            // 1. SELECT: move TOP ... DISTINCT ... ALL onto SELECT line; keep * or a single column/expression inline
            if (upper === 'SELECT' && i + 1 < len && indentOf(scopeLines[i + 1]) > leadLen) {
                var selSlice = collectChildSlice(i, leadLen);
                var selChildren = formatRedgateScope(selSlice.children, leadLen + 4);
                var header = indentStr + 'SELECT';

                if (selChildren.length > 0) {
                    var firstChildTrim = selChildren[0].trim();
                    var modMatch = firstChildTrim.match(/^((?:(?:TOP\s*(?:\([^)]*\)|\d+)(?:\s+PERCENT)?(?:\s+WITH\s+TIES)?|DISTINCT|ALL)\s*)+)(.*)$/i);
                    if (modMatch && modMatch[1].trim()) {
                        var modifiers = modMatch[1].trim().replace(/\s+/g, ' ').toUpperCase();
                        header += ' ' + modifiers;
                        var rest = modMatch[2].trim();
                        if (rest) {
                            selChildren[0] = ' '.repeat(leadLen + 4) + rest;
                        } else {
                            selChildren.shift();
                        }
                    }
                }

                if (selChildren.length === 1) {
                    var singleSelectItem = selChildren[0].trim();
                    if (singleSelectItem && !/^--|^\/\*/.test(singleSelectItem)) {
                        header += ' ' + singleSelectItem;
                        selChildren = [];
                    }
                }

                result.push(header);
                for (var sc = 0; sc < selChildren.length; sc++) result.push(selChildren[sc]);
                i = selSlice.nextIdx;
                continue;
            }

            // 2. FROM: merge first table, put JOIN flush at leadLen, ON at leadLen + 4, AND/OR at leadLen + 7
            if (upper === 'FROM' && i + 1 < len && indentOf(scopeLines[i + 1]) > leadLen) {
                var fromSlice = collectChildSlice(i, leadLen);
                var ch = fromSlice.children;
                var idx = 0;

                if (ch.length > 0) {
                    var firstTrim = ch[0].trim();
                    if (/^[\-\/]\*|^--/.test(firstTrim)) {
                        result.push(indentStr + 'FROM');
                    } else if (firstTrim === '(') {
                        var drvBlock = collectBalancedFromChildren(ch, 0);
                        result.push(indentStr + 'FROM (');
                        var innerDrv = drvBlock.block.slice(1, -1);
                        var formattedDrv = formatRedgateScope(shiftLinesBy(innerDrv, -4), leadLen + 4);
                        for (var di = 0; di < formattedDrv.length; di++) result.push(formattedDrv[di]);
                        if (drvBlock.block.length > 1) {
                            result.push(indentStr + drvBlock.block[drvBlock.block.length - 1].trim());
                        }
                        idx = drvBlock.nextPos;
                    } else {
                        result.push(indentStr + 'FROM ' + firstTrim);
                        idx = 1;
                    }
                } else {
                    result.push(indentStr + 'FROM');
                }

                var joinBaseRegex = /^(?:(?:INNER|LEFT|RIGHT|FULL|CROSS)\s+(?:OUTER\s+)?JOIN|JOIN|CROSS\s+APPLY|OUTER\s+APPLY)\b/i;

                while (idx < ch.length) {
                    var cLine = ch[idx];
                    var cTrim = cLine.trim();
                    var cIndent = indentOf(cLine);

                    if (cIndent === leadLen + 4 && joinBaseRegex.test(cTrim)) {
                        var joinParenStats = countTopLevelParensAndCase(cTrim);
                        if (joinParenStats.parenDelta > 0) {
                            var joinBlk = collectBalancedFromChildren(ch, idx);
                            var jHead = joinBlk.block[0].trim();
                            result.push(indentStr + jHead);
                            var innerJoinSub = joinBlk.block.slice(1, -1);
                            var fmtJoinSub = formatRedgateScope(shiftLinesBy(innerJoinSub, -4), leadLen + 4);
                            for (var ji = 0; ji < fmtJoinSub.length; ji++) result.push(fmtJoinSub[ji]);
                            if (joinBlk.block.length > 1) {
                                var closingJoinLine = joinBlk.block[joinBlk.block.length - 1].trim();
                                var closeOnIdx = findTopLevelOnIndex(closingJoinLine);
                                if (closeOnIdx > 0) {
                                    result.push(indentStr + closingJoinLine.slice(0, closeOnIdx).trimEnd());
                                    result.push(' '.repeat(leadLen + 4) + closingJoinLine.slice(closeOnIdx).trim());
                                } else {
                                    result.push(indentStr + closingJoinLine);
                                }
                            }
                            idx = joinBlk.nextPos;
                        } else {
                            var onIdx = findTopLevelOnIndex(cTrim);
                            if (onIdx > 0) {
                                result.push(indentStr + cTrim.slice(0, onIdx).trimEnd());
                                result.push(' '.repeat(leadLen + 4) + cTrim.slice(onIdx).trim());
                            } else {
                                result.push(indentStr + cTrim);
                            }
                            idx++;
                        }

                        // Align ON's following AND/OR branches (plus any nested subqueries inside ON) to ON + 3 (= leadLen + 7)
                        var onCondGroup = [];
                        while (idx < ch.length) {
                            var nextC = ch[idx];
                            var nextCTrim = nextC.trim();
                            var nextCIndent = indentOf(nextC);
                            if (nextCIndent === leadLen + 4 && joinBaseRegex.test(nextCTrim)) break;
                            if (nextCIndent === leadLen + 4 && !/^(?:AND|OR)\b/i.test(nextCTrim)) break;
                            onCondGroup.push(nextC);
                            idx++;
                        }
                        if (onCondGroup.length > 0) {
                            var fmtOnGroup = formatRedgateScope(onCondGroup, leadLen + 4);
                            var shiftedOnGroup = shiftLinesBy(fmtOnGroup, 3);
                            for (var oi = 0; oi < shiftedOnGroup.length; oi++) result.push(shiftedOnGroup[oi]);
                        }
                        continue;
                    }

                    // Comma-separated FROM table or nested expression inside FROM
                    var subBlock = collectBalancedFromChildren(ch, idx);
                    var fmtSub = formatRedgateScope(subBlock.block, leadLen + 4);
                    var shiftedSub = shiftLinesBy(fmtSub, 1); // align under 'FROM ' (leadLen + 5)
                    for (var si = 0; si < shiftedSub.length; si++) result.push(shiftedSub[si]);
                    idx = subBlock.nextPos;
                }

                i = fromSlice.nextIdx;
                continue;
            }

            // 3. WHERE / HAVING / SET / VALUES / INSERT INTO: inline first item & align continuation under item column
            if ((upper === 'WHERE' || upper === 'HAVING' || upper === 'SET' || upper === 'VALUES' || upper === 'INSERT INTO')
                && i + 1 < len && indentOf(scopeLines[i + 1]) > leadLen) {
                var clSlice = collectChildSlice(i, leadLen);
                var clChildren = formatRedgateScope(clSlice.children, leadLen + 4);

                if (clChildren.length > 0 && !/^--|^\/\*/.test(clChildren[0].trim())) {
                    var firstLineTrim = clChildren[0].trim();
                    if (upper === 'INSERT INTO' && firstLineTrim.endsWith('(') && clChildren.length > 1) {
                        result.push(indentStr + tr + ' ' + firstLineTrim);
                        for (var ii = 1; ii < clChildren.length; ii++) result.push(clChildren[ii]);
                    } else if (upper === 'VALUES' && firstLineTrim === '(') {
                        result.push(indentStr + tr);
                        for (var vi = 0; vi < clChildren.length; vi++) result.push(clChildren[vi]);
                    } else {
                        result.push(indentStr + tr + ' ' + firstLineTrim);
                        var shiftDelta = (tr.length + 1) - 4;
                        var shiftedTail = shiftLinesBy(clChildren.slice(1), shiftDelta);
                        for (var ti = 0; ti < shiftedTail.length; ti++) result.push(shiftedTail[ti]);
                    }
                } else {
                    result.push(indentStr + tr);
                    for (var ci = 0; ci < clChildren.length; ci++) result.push(clChildren[ci]);
                }

                i = clSlice.nextIdx;
                continue;
            }

            // 4. Parenthesized subquery or CASE/paren block inside SELECT/WHERE/etc.
            if (i + 1 < len && indentOf(scopeLines[i + 1]) > leadLen) {
                var nestedSlice = collectChildSlice(i, leadLen);
                var formattedNested = formatRedgateScope(nestedSlice.children, leadLen + 4);
                result.push(raw);
                for (var ni = 0; ni < formattedNested.length; ni++) result.push(formattedNested[ni]);
                i = nestedSlice.nextIdx;
                continue;
            }

            result.push(raw);
        }

        return result;
    }

    function applyProceduralBlockIndentation(lines) {
        var out = [];
        var procDepth = 0;
        var caseDepth = 0;

        for (var i = 0; i < lines.length; i++) {
            var ln = lines[i];
            var tr = ln.trim();
            if (!tr) {
                out.push('');
                continue;
            }

            var upper = tr.toUpperCase();
            var isProcEnd = /^(?:END\s+TRY|END\s+CATCH|END\b(?:\s*;)?)$/i.test(tr) && caseDepth === 0;
            if (isProcEnd && procDepth > 0) {
                procDepth--;
            }

            var blockPrefix = procDepth > 0 ? ' '.repeat(procDepth * 4) : '';
            out.push(blockPrefix + ln);

            var stats = countTopLevelParensAndCase(tr);
            caseDepth += stats.caseOpens;
            var remainingEnds = stats.endTokens;
            if (isProcEnd && remainingEnds > 0) {
                remainingEnds--;
            }
            while (remainingEnds > 0 && caseDepth > 0) {
                caseDepth--;
                remainingEnds--;
            }

            if (/^BEGIN\b(?!\s+(?:TRAN|TRANSACTION|DISTRIBUTED|DIALOG|CONVERSATION)\b)/i.test(tr)) {
                procDepth++;
            }
        }

        return out;
    }

    function formatSingleStatementDefault(stmtCode, keepInInline) {
        var masked = maskTableHints(stmtCode);
        var maskedIds = maskContextualIdentifiers(masked.code);
        var baseFormatted;
        try {
            baseFormatted = window.sqlFormatter.format(maskedIds.code, {
                language: 'tsql',
                keywordCase: 'upper',
                functionCase: 'upper',
                dataTypeCase: 'upper',
                tabWidth: 4,
                expressionWidth: keepInInline ? 140 : 50,
                linesBetweenQueries: 1
            });
        } catch (e) {
            return stmtCode.trim();
        }

        var lines = baseFormatted.split(/\r?\n/);
        lines = preNormalizeProceduralAndCteLines(lines);
        lines = collapseCompactOverClauses(lines);
        lines = formatRedgateScope(lines, 0);
        lines = applyProceduralBlockIndentation(lines);
        var unmaskedIdsText = unmaskContextualIdentifiers(lines.join('\n'), maskedIds);
        lines = wrapAndFormatInClauses(unmaskedIdsText.split(/\r?\n/), keepInInline);

        return unmaskTableHints(lines.join('\n'), masked.hints).trim();
    }

    function formatSingleStatementCollapsed(stmtCode) {
        var masked = maskTableHints(stmtCode);
        var maskedIds = maskContextualIdentifiers(masked.code);
        var baseFormatted;
        try {
            baseFormatted = window.sqlFormatter.format(maskedIds.code, {
                language: 'tsql',
                keywordCase: 'upper',
                functionCase: 'upper',
                dataTypeCase: 'upper',
                tabWidth: 4,
                expressionWidth: 1000,
                linesBetweenQueries: 1
            });
        } catch (e) {
            return stmtCode.trim();
        }

        var lines = baseFormatted.split(/\r?\n/);
        lines = preNormalizeProceduralAndCteLines(lines);

        var out = [];
        var currentLine = '';
        var prevEndsWithComment = false;
        var prevWasCommentOnly = false;
        var prevEndsWithCteComma = false;
        var inBlockComment = false;
        var parenDepth = 0;
        var caseDepth = 0;
        var procDepth = 0;

        var topClauseStartRegex = /^(?:SELECT|FROM|(?:INNER|LEFT|RIGHT|FULL|CROSS)\s+(?:OUTER\s+)?JOIN|JOIN|CROSS\s+APPLY|OUTER\s+APPLY|WHERE|GROUP\s+BY|HAVING|ORDER\s+BY|UNION(?:\s+ALL)?|EXCEPT|INTERSECT|INSERT\s+INTO|VALUES|OUTPUT|RETURN|UPDATE|SET|DELETE|MERGE|USING|WHEN|BEGIN(?:\s+TRY|\s+CATCH)?|ELSE|END(?:\s+TRY|\s+CATCH)?)\b/i;

        function flushLine() {
            if (currentLine) {
                out.push(currentLine);
                currentLine = '';
            }
        }

        for (var i = 0; i < lines.length; i++) {
            var tr = lines[i].trim();
            if (!tr) continue;

            var isCommentOnly = inBlockComment || /^--/.test(tr) || /^\/\*[\s\S]*\*\/$/.test(tr);
            if (!inBlockComment && /^\/\*/.test(tr) && tr.indexOf('*/') === -1) {
                inBlockComment = true;
                isCommentOnly = true;
            } else if (inBlockComment && tr.indexOf('*/') !== -1) {
                inBlockComment = false;
            }

            var isProcEnd = !isCommentOnly && (parenDepth === 0 && caseDepth === 0 && /^(?:END(?:\s+TRY|\s+CATCH)?\b)/i.test(tr));
            var isProcBegin = !isCommentOnly && (parenDepth === 0 && caseDepth === 0 && /^BEGIN\b(?!\s+(?:TRAN|TRANSACTION|DISTRIBUTED|DIALOG|CONVERSATION)\b)/i.test(tr));

            if (isProcEnd && procDepth > 0) {
                procDepth--;
            }

            var isCteNext = !isCommentOnly && parenDepth === 0 && caseDepth === 0 && prevEndsWithCteComma && /^[a-zA-Z0-9_\[\]"]+(?:\s*\([^)]*\))?\s+AS\s*\(/i.test(tr);
            var isClauseBreak = (parenDepth === 0 && caseDepth === 0 && topClauseStartRegex.test(tr)) || isCteNext || isCommentOnly;

            var linePrefix = procDepth > 0 ? ' '.repeat(procDepth * 4) : '';

            if (!currentLine) {
                currentLine = linePrefix + tr;
            } else if (prevEndsWithComment || prevWasCommentOnly || isClauseBreak) {
                flushLine();
                currentLine = linePrefix + tr;
            } else {
                var noSpaceBefore = /^[\),;\]]/.test(tr);
                var noSpaceAfter = /[\(\[]$/.test(currentLine);
                if (noSpaceBefore || noSpaceAfter) {
                    currentLine += tr;
                } else {
                    currentLine += ' ' + tr;
                }
            }

            if (isCommentOnly) {
                prevEndsWithComment = true;
                prevWasCommentOnly = true;
                prevEndsWithCteComma = false;
                continue;
            }

            var stats = countTopLevelParensAndCase(tr);
            parenDepth += stats.parenDelta;
            if (parenDepth < 0) parenDepth = 0;
            caseDepth += stats.caseOpens;
            var remEnds = stats.endTokens;
            if (isProcEnd && remEnds > 0) remEnds--;
            while (remEnds > 0 && caseDepth > 0) {
                caseDepth--;
                remEnds--;
            }
            if (isProcBegin) {
                procDepth++;
            }

            prevEndsWithComment = stats.hasTrailingLineComment;
            prevWasCommentOnly = false;
            prevEndsWithCteComma = /\),\s*$/.test(tr);
        }

        flushLine();
        var formattedText = unmaskTableHints(unmaskContextualIdentifiers(out.join('\n'), maskedIds), masked.hints);
        return formattedText.trim();
    }

    function formatMultiBlockSql(code, mode) {
        if (!code || !code.trim()) return code;
        var keepInInline = getKeepInInlineSetting();
        var blocks = (typeof window.splitSqlStatementsForFormatting === 'function')
            ? window.splitSqlStatementsForFormatting(code)
            : [{ kind: 'stmt', text: code, leadingComments: [], trailingInlineComment: '', hadBlankBefore: false }];

        if (!blocks || blocks.length === 0) return code;

        var formattedEntries = [];
        for (var i = 0; i < blocks.length; i++) {
            var blk = blocks[i];
            if (blk.kind === 'raw') {
                formattedEntries.push({
                    text: blk.text,
                    kind: 'raw',
                    hadBlankBefore: false,
                    isDeclOrSet: false,
                    hasComments: false
                });
                continue;
            }
            if (blk.kind === 'go' || blk.kind === 'comment') {
                formattedEntries.push({
                    text: blk.text.trimEnd(),
                    kind: blk.kind,
                    hadBlankBefore: !!blk.hadBlankBefore,
                    isDeclOrSet: false,
                    hasComments: true
                });
                continue;
            }

            var bodyFormatted = (mode === 'collapsed')
                ? formatSingleStatementCollapsed(blk.text)
                : formatSingleStatementDefault(blk.text, keepInInline);

            if (blk.trailingInlineComment) {
                bodyFormatted += ' ' + blk.trailingInlineComment;
            }

            var fullBlockText = (blk.leadingComments && blk.leadingComments.length > 0)
                ? (blk.leadingComments.join('\n') + '\n' + bodyFormatted)
                : bodyFormatted;

            var bodyUpper = bodyFormatted.trim();
            var isDeclOrSet = /^(?:DECLARE|SET)\b/i.test(bodyUpper) && !/\b(?:SELECT|FROM|BEGIN)\b/i.test(bodyUpper);
            var isCatchOrElse = /^(?:BEGIN\s+CATCH|ELSE)\b/i.test(bodyUpper);

            formattedEntries.push({
                text: fullBlockText,
                kind: 'stmt',
                hadBlankBefore: !!blk.hadBlankBefore,
                isDeclOrSet: isDeclOrSet,
                isCatchOrElse: isCatchOrElse,
                hasComments: !!(blk.leadingComments && blk.leadingComments.length > 0)
            });
        }

        var joined = '';
        for (var k = 0; k < formattedEntries.length; k++) {
            var cur = formattedEntries[k];
            if (k === 0) {
                joined = cur.text;
                continue;
            }
            var prev = formattedEntries[k - 1];
            var useSingleNewline =
                cur.isCatchOrElse ||
                (prev.kind === 'stmt' && cur.kind === 'stmt' && prev.isDeclOrSet && cur.isDeclOrSet && !cur.hadBlankBefore && !prev.hasComments && !cur.hasComments);
            joined += (useSingleNewline ? '\n' : '\n\n') + cur.text;
        }

        return joined;
    }

    window.formatSqlDefault = (code) => {
        if (!window.sqlFormatter) {
            throw new Error("SQL Formatter is not loaded correctly.");
        }
        if (!code || !code.trim()) return code;
        return formatMultiBlockSql(code, 'default');
    };

    window.formatSqlCollapsed = (code) => {
        if (!window.sqlFormatter) {
            throw new Error("SQL Formatter is not loaded correctly.");
        }
        if (!code || !code.trim()) return code;
        return formatMultiBlockSql(code, 'collapsed');
    };
})();

window._oldFormatSql = (code) => {
    if (!window.sqlFormatter) {
        throw new Error("SQL Formatter is not loaded correctly.");
    }
    return window.sqlFormatter.format(code, {
        language: 'tsql',
        keywordCase: 'upper',
        linesBetweenQueries: 2
    });
};

function resolveFormatTargetEditor(editorOrId) {
    if (typeof monaco === 'undefined' || !monaco.editor) return null;
    if (editorOrId && typeof editorOrId.getModel === 'function') {
        return editorOrId;
    }
    var editorId = typeof editorOrId === 'string' && editorOrId ? editorOrId : 'query-editor';
    var editors = monaco.editor.getEditors();
    for (var i = 0; i < editors.length; i++) {
        var e = editors[i];
        var container = e.getContainerDomNode();
        if (container && (container.id === editorId || (container.parentElement && container.parentElement.id === editorId) || (container.closest && container.closest('#' + editorId)))) {
            return e;
        }
    }
    return editors.length > 0 ? editors[0] : null;
}

function findEditorByModel(model) {
    if (!model || typeof monaco === 'undefined' || !monaco.editor) return null;
    var editors = monaco.editor.getEditors() || [];
    for (var i = 0; i < editors.length; i++) {
        if (editors[i] && typeof editors[i].getModel === 'function' && editors[i].getModel() === model) {
            return editors[i];
        }
    }
    return null;
}

function getSqlFormatDotNetHelper() {
    if (window.globalShortcuts && window.globalShortcuts.queryRunnerInstance) {
        return window.globalShortcuts.queryRunnerInstance;
    }
    return window.sqlDotNetHelper || null;
}

function isQueryRunnerEditorForFormat(editor) {
    try {
        if (!editor || typeof editor.getContainerDomNode !== 'function') return false;
        var container = editor.getContainerDomNode();
        return !!(container && (
            container.id === 'query-editor' ||
            (container.parentElement && container.parentElement.id === 'query-editor') ||
            (container.closest && container.closest('#query-editor'))
        ));
    } catch (e) {
        return false;
    }
}

function shouldValidateSelectionForSyntax(sqlText) {
    if (!sqlText || !sqlText.trim()) return false;
    var len = sqlText.length;
    var i = 0;
    while (i < len) {
        var ch = sqlText.charAt(i);
        if (/\s/.test(ch)) { i++; continue; }
        if (ch === '-' && i + 1 < len && sqlText.charAt(i + 1) === '-') {
            i += 2;
            while (i < len && sqlText.charAt(i) !== '\r' && sqlText.charAt(i) !== '\n') i++;
            continue;
        }
        if (ch === '/' && i + 1 < len && sqlText.charAt(i + 1) === '*') {
            var depth = 1;
            i += 2;
            while (i < len && depth > 0) {
                if (sqlText.charAt(i) === '/' && i + 1 < len && sqlText.charAt(i + 1) === '*') { depth++; i += 2; }
                else if (sqlText.charAt(i) === '*' && i + 1 < len && sqlText.charAt(i + 1) === '/') { depth--; i += 2; }
                else i++;
            }
            continue;
        }
        break;
    }
    if (i >= len) return false;
    var m = sqlText.slice(i).match(/^([A-Za-z_][A-Za-z0-9_]*)\b([\s\S]*)$/);
    if (!m) return false;
    var firstWord = m[1].toUpperCase();
    if (firstWord === 'SET') {
        var rest = (m[2] || '').trimStart();
        if (rest.charAt(0) === '@') return true;
        return !/^[A-Za-z_\[][A-Za-z0-9_\]\s]*=/.test(rest);
    }
    return /^(?:SELECT|WITH|INSERT|UPDATE|DELETE|MERGE|CREATE|ALTER|DROP|TRUNCATE|DECLARE|EXEC|EXECUTE|IF|WHILE|BEGIN|DBCC|USE|GRANT|REVOKE|DENY|BACKUP|RESTORE|PRINT|WAITFOR|THROW|RAISERROR|GO)$/.test(firstWord);
}

function applySqlFormatMarkers(editor, model, baseLineNumber, baseColumn, errors) {
    if (!model || !errors || errors.length === 0) return '';
    var errSeverity = (typeof monaco !== 'undefined' && monaco.MarkerSeverity && monaco.MarkerSeverity.Error)
        ? monaco.MarkerSeverity.Error
        : 8;
    var baseLn = baseLineNumber || 1;
    var baseCol = baseColumn || 1;

    var markers = errors.map(function (err) {
        var rawLine = Math.max(1, err.line !== undefined ? err.line : (err.Line || 1));
        var rawCol = Math.max(1, err.column !== undefined ? err.column : (err.Column || 1));
        var rawEndLine = Math.max(rawLine, err.endLine !== undefined ? err.endLine : (err.EndLine || rawLine));
        var rawEndCol = Math.max(1, err.endColumn !== undefined ? err.endColumn : (err.EndColumn || (rawCol + 1)));
        var msg = err.message !== undefined ? err.message : (err.Message || 'SQL syntax error.');

        var sLine = baseLn + (rawLine - 1);
        var sCol = rawLine === 1 ? (baseCol + rawCol - 1) : rawCol;
        var eLine = baseLn + (rawEndLine - 1);
        var eCol = rawEndLine === 1 ? (baseCol + rawEndCol - 1) : rawEndCol;

        return {
            severity: errSeverity,
            source: 'T-SQL Formatter',
            message: msg,
            startLineNumber: sLine,
            startColumn: sCol,
            endLineNumber: eLine,
            endColumn: (eLine === sLine) ? Math.max(sCol + 1, eCol) : eCol
        };
    });

    if (typeof monaco !== 'undefined' && monaco.editor && typeof monaco.editor.setModelMarkers === 'function') {
        monaco.editor.setModelMarkers(model, 'tsql-format-syntax', markers);
    }
    if (editor) {
        editor.__hasFormatSyntaxMarkers = true;
        if (markers.length > 0 && typeof editor.revealLineInCenterIfOutsideViewport === 'function') {
            editor.revealLineInCenterIfOutsideViewport(markers[0].startLineNumber);
        }
    }

    var first = markers[0];
    var summary = 'Line ' + first.startLineNumber + ', Col ' + first.startColumn + ': ' + first.message;
    if (markers.length > 1) {
        var extra = markers.length - 1;
        summary += ' (+' + extra + ' more syntax ' + (extra === 1 ? 'error' : 'errors') + ')';
    }
    return summary;
}

window.clearSqlFormatMarkers = (editorOrId) => {
    try {
        var editor = resolveFormatTargetEditor(editorOrId);
        if (!editor) return;
        editor.__hasFormatSyntaxMarkers = false;
        var model = editor.getModel();
        if (model && typeof monaco !== 'undefined' && monaco.editor && typeof monaco.editor.setModelMarkers === 'function') {
            monaco.editor.setModelMarkers(model, 'tsql-format-syntax', []);
        }
    } catch (e) { }
};

async function validateSqlBeforeFormattingAsync(editor, model, codeToFormat, baseLineNumber, baseColumn, isPartialSelection) {
    var shouldValidate = !isPartialSelection || shouldValidateSelectionForSyntax(codeToFormat);
    var helper = getSqlFormatDotNetHelper();
    var isRunner = isQueryRunnerEditorForFormat(editor);

    if (shouldValidate && helper && typeof helper.invokeMethodAsync === 'function') {
        try {
            var errors = await helper.invokeMethodAsync('ValidateSqlSyntaxForFormatting', codeToFormat);
            if (errors && errors.length > 0) {
                var summary = applySqlFormatMarkers(editor, model, baseLineNumber, baseColumn, errors);
                if (isRunner) {
                    try { await helper.invokeMethodAsync('ReportFormatError', summary); } catch (re) { }
                }
                return { valid: false, error: summary };
            }
        } catch (e) { }
    }

    if (editor) {
        editor.__hasFormatSyntaxMarkers = false;
    }
    if (model && typeof monaco !== 'undefined' && monaco.editor && typeof monaco.editor.setModelMarkers === 'function') {
        monaco.editor.setModelMarkers(model, 'tsql-format-syntax', []);
    }
    if (isRunner && helper && typeof helper.invokeMethodAsync === 'function') {
        try { await helper.invokeMethodAsync('ReportFormatError', ''); } catch (re) { }
    }
    return { valid: true, error: null };
}

window.formatSqlEditor = async (editorOrId) => {
    if (!window.sqlFormatter) {
        throw new Error("SQL Formatter is not loaded correctly.");
    }

    var editor = resolveFormatTargetEditor(editorOrId);
    if (!editor) {
        throw new Error("Editor not found.");
    }

    var model = editor.getModel();
    var selection = editor.getSelection();
    var hasSelection = selection && !selection.isEmpty();

    var codeToFormat = hasSelection ? model.getValueInRange(selection) : editor.getValue();
    if (!codeToFormat || !codeToFormat.trim()) {
        window.clearSqlFormatMarkers(editor);
        return null;
    }

    var rangeToReplace = hasSelection ? selection : model.getFullModelRange();
    var validation = await validateSqlBeforeFormattingAsync(
        editor,
        model,
        codeToFormat,
        rangeToReplace.startLineNumber,
        rangeToReplace.startColumn,
        hasSelection
    );
    if (!validation.valid) {
        return validation.error;
    }

    var formatted;
    try {
        formatted = window.formatSql(codeToFormat);
    } catch (fmtErr) {
        var msg = (fmtErr && fmtErr.message ? fmtErr.message : String(fmtErr)).split('\n')[0].replace(/^Error:\s*/i, '').trim();
        var helper = getSqlFormatDotNetHelper();
        if (isQueryRunnerEditorForFormat(editor) && helper && typeof helper.invokeMethodAsync === 'function') {
            try { await helper.invokeMethodAsync('ReportFormatError', msg); } catch (re) { }
        }
        return msg;
    }

    editor.pushUndoStop();
    editor.executeEdits('formatter', [{
        range: rangeToReplace,
        text: formatted,
        forceMoveMarkers: true
    }]);
    editor.pushUndoStop();
    return null;
};

window.getQueryExecutionInput = (editorId) => {
    try {
        if (typeof monaco === 'undefined' || !monaco.editor) return null;
        var editors = monaco.editor.getEditors();
        var editor = null;

        for (var i = 0; i < editors.length; i++) {
            var e = editors[i];
            var container = e.getContainerDomNode();
            if (container && (container.id === editorId || (container.parentElement && container.parentElement.id === editorId) || (container.closest && container.closest('#' + editorId)))) {
                editor = e;
                break;
            }
        }

        if (!editor && editors.length > 0) {
            editor = editors[0];
        }
        if (!editor) return null;

        var model = editor.getModel();
        if (!model) return null;

        var fullText = model.getValue() || "";
        var selectedText = "";
        var startLineNumber = 1;

        var selection = editor.getSelection();
        if (selection && (selection.startLineNumber !== selection.endLineNumber || selection.startColumn !== selection.endColumn)) {
            selectedText = model.getValueInRange(selection) || "";
            startLineNumber = selection.startLineNumber || 1;
        }

        return {
            fullText: fullText,
            selectedText: selectedText,
            startLineNumber: startLineNumber
        };
    } catch (e) {
        return null;
    }
};

(function initQueryBlockExecutionSupport() {
    var ddlIfTargetWords = new Set([
        'TABLE', 'VIEW', 'PROC', 'PROCEDURE', 'FUNCTION', 'TRIGGER', 'INDEX',
        'CONSTRAINT', 'COLUMN', 'SCHEMA', 'DATABASE', 'TYPE', 'SEQUENCE',
        'SYNONYM', 'USER', 'LOGIN', 'ROLE', 'RULE', 'DEFAULT', 'STATISTICS'
    ]);
    var alterDropClauseWords = new Set(['COLUMN', 'CONSTRAINT', 'PERIOD', 'INDEX', 'DEFAULT']);
    var ddlModuleTargets = new Set(['PROC', 'PROCEDURE', 'FUNCTION', 'TRIGGER']);
    var mergeOrDdlAfterWords = new Set(['ON', 'AFTER', 'INSTEAD', 'OF', 'FOR']);
    var setJoinOpWords = new Set(['UNION', 'INTERSECT', 'EXCEPT']);
    var nonWithCteNextWords = new Set([
        'RESULT', 'ENCRYPTION', 'SCHEMABINDING', 'GRANT', 'EXECUTE',
        'CHECK', 'READ_ONLY', 'MARK', 'MOVE', 'REPLACE', 'RECOVERY', 'NORECOVERY',
        'STATS', 'RECOMPILE', 'VIEW_METADATA'
    ]);
    var topLevelStarters = new Set([
        'SELECT', 'WITH', 'INSERT', 'UPDATE', 'DELETE', 'MERGE',
        'EXEC', 'EXECUTE', 'CREATE', 'ALTER', 'DROP', 'TRUNCATE',
        'DECLARE', 'SET', 'USE', 'PRINT', 'DBCC', 'WAITFOR',
        'RAISERROR', 'THROW', 'RETURN', 'BULK', 'IF', 'WHILE',
        'GRANT', 'REVOKE', 'DENY', 'BACKUP', 'RESTORE',
        'COMMIT', 'ROLLBACK', 'SAVE', 'BEGIN'
    ]);
    var blockingPunct = new Set(['.', ',', '(', '=', '+', '-', '/', '<', '>', '!', '%', '&', '|', '^', '~']);
    var nonStmtSetPrevWords = new Set([
        'SELECT', 'DISTINCT', 'WHERE', 'AND', 'OR', 'NOT', 'ON', 'HAVING',
        'GROUP', 'ORDER', 'BY', 'IN', 'LIKE', 'BETWEEN', 'IS', 'AS',
        'CASE', 'WHEN', 'THEN', 'ELSE', 'FROM', 'JOIN', 'INNER', 'LEFT',
        'RIGHT', 'FULL', 'CROSS', 'INTO', 'VALUES', 'SET'
    ]);
    var nonStmtSetNextWords = new Set([
        'FROM', 'WHERE', 'AND', 'OR', 'GROUP', 'ORDER', 'HAVING',
        'ASC', 'DESC', 'UNION', 'INTERSECT', 'EXCEPT', 'AS', 'INTO',
        'VALUES', 'IN', 'IS', 'LIKE', 'BETWEEN', 'NULL', 'NOT'
    ]);

    function isQueryRunnerEditor(editor) {
        try {
            if (!editor || typeof editor.getContainerDomNode !== 'function') return false;
            var container = editor.getContainerDomNode();
            return !!(container && (
                container.id === 'query-editor' ||
                (container.parentElement && container.parentElement.id === 'query-editor') ||
                (container.closest && container.closest('#query-editor'))
            ));
        } catch (e) {
            return false;
        }
    }

    function resolveQueryEditor(editorOrId) {
        if (editorOrId && typeof editorOrId.getModel === 'function') {
            return editorOrId;
        }
        var targetId = typeof editorOrId === 'string' && editorOrId ? editorOrId : 'query-editor';
        if (typeof monaco === 'undefined' || !monaco.editor) return null;
        var editors = monaco.editor.getEditors();
        for (var i = 0; i < editors.length; i++) {
            var e = editors[i];
            var container = e.getContainerDomNode();
            if (container && (container.id === targetId || (container.parentElement && container.parentElement.id === targetId) || (container.closest && container.closest('#' + targetId)))) {
                return e;
            }
        }
        return editors.length > 0 ? editors[0] : null;
    }

    function isIdentStart(ch) {
        return (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch === '_' || ch === '@' || ch === '#';
    }

    function isIdentPart(ch) {
        return isIdentStart(ch) || (ch >= '0' && ch <= '9') || ch === '$';
    }

    function tokenizeSqlModelForExecution(model) {
        var tokens = [];
        var lineCount = model.getLineCount();
        var inSingleQuote = false;
        var inBracketIdent = false;
        var inDoubleQuote = false;
        var openToken = null;
        var blockCommentDepth = 0;

        for (var lineNum = 1; lineNum <= lineCount; lineNum++) {
            var line = model.getLineContent(lineNum) || '';
            var len = line.length;
            if (len === 0) continue;

            if (!inSingleQuote && !inBracketIdent && !inDoubleQuote && blockCommentDepth === 0) {
                var goCheck = line.replace(/--.*$/, '').trim();
                if (/^GO(?:\s+\d+)?$/i.test(goCheck)) {
                    tokens.push({
                        kind: 'go',
                        upper: 'GO',
                        startLine: lineNum,
                        startCol: 1,
                        endLine: lineNum,
                        endCol: len + 1
                    });
                    continue;
                }
            }

            var i = 0;
            while (i < len) {
                var ch = line[i];

                if (blockCommentDepth > 0) {
                    if (ch === '/' && i + 1 < len && line[i + 1] === '*') {
                        blockCommentDepth++;
                        i += 2;
                    } else if (ch === '*' && i + 1 < len && line[i + 1] === '/') {
                        blockCommentDepth--;
                        i += 2;
                    } else {
                        i++;
                    }
                    continue;
                }

                if (inSingleQuote) {
                    if (ch === "'") {
                        if (i + 1 < len && line[i + 1] === "'") {
                            i += 2;
                        } else {
                            inSingleQuote = false;
                            i++;
                            if (openToken) {
                                openToken.endLine = lineNum;
                                openToken.endCol = i + 1;
                                tokens.push(openToken);
                                openToken = null;
                            }
                        }
                    } else {
                        i++;
                    }
                    continue;
                }

                if (inBracketIdent) {
                    if (ch === ']') {
                        if (i + 1 < len && line[i + 1] === ']') {
                            i += 2;
                        } else {
                            inBracketIdent = false;
                            i++;
                            if (openToken) {
                                openToken.endLine = lineNum;
                                openToken.endCol = i + 1;
                                tokens.push(openToken);
                                openToken = null;
                            }
                        }
                    } else {
                        i++;
                    }
                    continue;
                }

                if (inDoubleQuote) {
                    if (ch === '"') {
                        if (i + 1 < len && line[i + 1] === '"') {
                            i += 2;
                        } else {
                            inDoubleQuote = false;
                            i++;
                            if (openToken) {
                                openToken.endLine = lineNum;
                                openToken.endCol = i + 1;
                                tokens.push(openToken);
                                openToken = null;
                            }
                        }
                    } else {
                        i++;
                    }
                    continue;
                }

                if (ch === ' ' || ch === '\t' || ch === '\r') {
                    i++;
                    continue;
                }

                if (ch === '-' && i + 1 < len && line[i + 1] === '-') {
                    break;
                }

                if (ch === '/' && i + 1 < len && line[i + 1] === '*') {
                    blockCommentDepth = 1;
                    i += 2;
                    continue;
                }

                if (ch === "'") {
                    openToken = {
                        kind: 'literal',
                        upper: '',
                        startLine: lineNum,
                        startCol: i + 1,
                        endLine: lineNum,
                        endCol: i + 2
                    };
                    inSingleQuote = true;
                    i++;
                    continue;
                }

                if (ch === '[') {
                    openToken = {
                        kind: 'ident',
                        upper: '',
                        startLine: lineNum,
                        startCol: i + 1,
                        endLine: lineNum,
                        endCol: i + 2
                    };
                    inBracketIdent = true;
                    i++;
                    continue;
                }

                if (ch === '"') {
                    openToken = {
                        kind: 'ident',
                        upper: '',
                        startLine: lineNum,
                        startCol: i + 1,
                        endLine: lineNum,
                        endCol: i + 2
                    };
                    inDoubleQuote = true;
                    i++;
                    continue;
                }

                if ((ch === 'N' || ch === 'n') && i + 1 < len && line[i + 1] === "'") {
                    openToken = {
                        kind: 'literal',
                        upper: '',
                        startLine: lineNum,
                        startCol: i + 1,
                        endLine: lineNum,
                        endCol: i + 3
                    };
                    inSingleQuote = true;
                    i += 2;
                    continue;
                }

                if (isIdentStart(ch)) {
                    var wStart = i;
                    i++;
                    while (i < len && isIdentPart(line[i])) {
                        i++;
                    }
                    var isKeywordCandidate = (ch !== '@' && ch !== '#');
                    var wordSlice = isKeywordCandidate && (i - wStart <= 32)
                        ? line.slice(wStart, i).toUpperCase()
                        : '';
                    tokens.push({
                        kind: isKeywordCandidate ? 'word' : 'ident',
                        upper: wordSlice,
                        startLine: lineNum,
                        startCol: wStart + 1,
                        endLine: lineNum,
                        endCol: i + 1
                    });
                    continue;
                }

                if (ch >= '0' && ch <= '9') {
                    var nStart = i;
                    i++;
                    while (i < len && ((line[i] >= '0' && line[i] <= '9') || line[i] === '.' || line[i] === 'x' || line[i] === 'X' || (line[i] >= 'a' && line[i] <= 'f') || (line[i] >= 'A' && line[i] <= 'F'))) {
                        i++;
                    }
                    tokens.push({
                        kind: 'literal',
                        upper: '',
                        startLine: lineNum,
                        startCol: nStart + 1,
                        endLine: lineNum,
                        endCol: i + 1
                    });
                    continue;
                }

                tokens.push({
                    kind: ch === ';' ? 'semi' : 'punct',
                    upper: ch,
                    startLine: lineNum,
                    startCol: i + 1,
                    endLine: lineNum,
                    endCol: i + 2
                });
                i++;
            }
        }

        if (openToken) {
            var lastLen = (model.getLineContent(lineCount) || '').length;
            openToken.endLine = lineCount;
            openToken.endCol = lastLen + 1;
            tokens.push(openToken);
        }

        return tokens;
    }

    function isCteWithAt(tokens, idx) {
        var t1 = tokens[idx + 1];
        if (!t1 || (t1.kind !== 'word' && t1.kind !== 'ident')) return false;
        if (t1.kind === 'word' && nonWithCteNextWords.has(t1.upper)) return false;
        var t2 = tokens[idx + 2];
        if (!t2) return false;
        if (t2.kind === 'word' && t2.upper === 'AS') return true;
        if (t2.kind === 'punct' && t2.upper === '(') {
            var depth = 0;
            for (var k = idx + 2; k < tokens.length && k < idx + 200; k++) {
                var tk = tokens[k];
                if (tk.kind === 'punct' && tk.upper === '(') depth++;
                else if (tk.kind === 'punct' && tk.upper === ')') {
                    depth--;
                    if (depth === 0) {
                        var afterParen = tokens[k + 1];
                        return !!(afterParen && afterParen.kind === 'word' && afterParen.upper === 'AS');
                    }
                }
            }
        }
        return false;
    }

    function shouldStartNewSqlStatement(stmt, tokens, idx, prevWord, prevPrevWord, prevPunct) {
        if (!stmt) return false;
        var tok = tokens[idx];
        if (tok.kind !== 'word' || !topLevelStarters.has(tok.upper)) return false;
        if (blockingPunct.has(prevPunct)) return false;

        var u = tok.upper;
        var nextTok = tokens[idx + 1];
        var nextUpper = nextTok ? nextTok.upper : '';

        if (stmt.isDdlModule && !stmt.moduleCompleted) {
            return false;
        }

        if (stmt.isIfOrWhile && stmt.awaitingBody) {
            return false;
        }

        if (u === 'SELECT') {
            if (stmt.expectingInsertSource || stmt.awaitingCteMain) return false;
            if (stmt.isDdlView && prevWord === 'AS') {
                stmt.seenViewSelect = true;
                return false;
            }
            if (setJoinOpWords.has(prevWord) || prevWord === 'AS') return false;
            if (prevWord === 'ALL' && prevPrevWord === 'UNION') return false;
            return true;
        }

        if (u === 'WITH') {
            if (stmt.isDdlView && prevWord === 'AS') {
                stmt.awaitingCteMain = true;
                return false;
            }
            if (prevWord === 'AS' || prevWord === 'REVOKE' || prevWord === 'GRANT' || prevWord === 'DENY') return false;
            return isCteWithAt(tokens, idx);
        }

        if (u === 'INSERT' || u === 'UPDATE' || u === 'DELETE' || u === 'MERGE') {
            if (stmt.awaitingCteMain) return false;
            if (stmt.activeDmlKind === 'MERGE' && prevWord === 'THEN') return false;
            if (mergeOrDdlAfterWords.has(prevWord)) return false;
            return true;
        }

        if (u === 'SET') {
            if ((stmt.activeDmlKind === 'UPDATE' || stmt.activeDmlKind === 'MERGE') && !stmt.sawUpdateSet) return false;
            if (stmt.activeDmlKind === 'MERGE' && prevWord === 'UPDATE') return false;
            if (prevWord === 'DELETE' || prevWord === 'UPDATE') return false;
            if (nonStmtSetPrevWords.has(prevWord)) return false;
            if (!nextTok || (nextTok.kind !== 'word' && nextTok.kind !== 'ident') || nonStmtSetNextWords.has(nextUpper)) return false;
            return true;
        }

        if (u === 'EXEC' || u === 'EXECUTE') {
            if (stmt.expectingInsertSource) return false;
            if (prevWord === 'WITH') return false;
            return true;
        }

        if (u === 'ALTER' && stmt.root === 'CREATE' && prevWord === 'OR') {
            return false;
        }

        if (u === 'DROP' && stmt.root === 'ALTER') {
            if (alterDropClauseWords.has(nextUpper)) return false;
        }

        if (u === 'IF' && (stmt.root === 'DROP' || stmt.root === 'CREATE' || stmt.root === 'ALTER')) {
            if (ddlIfTargetWords.has(prevWord) || (prevWord === 'NOT' && nextUpper === 'EXISTS')) return false;
        }

        if (u === 'RETURN' && stmt.root === 'CREATE' && prevWord === 'AS') {
            return false;
        }

        if (u === 'BEGIN' && (nextUpper === 'TRY' || nextUpper === 'CATCH')) {
            return true;
        }

        return true;
    }

    function parseSqlStatementsForExecution(model) {
        var tokens = tokenizeSqlModelForExecution(model);
        var statements = [];
        var currentStmt = null;
        var parenDepth = 0;
        var controlStack = [];
        var prevWord = '';
        var prevPrevWord = '';
        var prevPunct = '';

        function pushStatement() {
            if (currentStmt) {
                statements.push({
                    startLineNumber: currentStmt.startLineNumber,
                    startColumn: currentStmt.startColumn,
                    endLineNumber: currentStmt.endLineNumber,
                    endColumn: currentStmt.endColumn
                });
                currentStmt = null;
            }
        }

        function beginStatementFromToken(tok, idx) {
            var u = tok.kind === 'word' ? tok.upper : '';
            var nextTok = tokens[idx + 1];
            var nextUpper = nextTok ? nextTok.upper : '';
            var next2 = tokens[idx + 2];
            var next3 = tokens[idx + 3];

            var isDdlModule = false;
            var isDdlView = false;
            if (u === 'CREATE' || u === 'ALTER') {
                var targetTok = (nextUpper === 'OR' && next2 && next2.upper === 'ALTER') ? next3 : nextTok;
                if (targetTok && targetTok.kind === 'word') {
                    if (ddlModuleTargets.has(targetTok.upper)) isDdlModule = true;
                    else if (targetTok.upper === 'VIEW') isDdlView = true;
                }
            }

            currentStmt = {
                root: u,
                activeDmlKind: u,
                startLineNumber: tok.startLine,
                startColumn: tok.startCol,
                endLineNumber: tok.endLine,
                endColumn: tok.endCol,
                awaitingCteMain: (u === 'WITH'),
                expectingInsertSource: (u === 'INSERT'),
                isDdlModule: isDdlModule,
                isDdlView: isDdlView,
                seenModuleAs: false,
                moduleBodyMode: '',
                awaitingCatchAfterTry: false,
                finishingCatchOnWord: false,
                moduleCompleted: false,
                seenViewSelect: false,
                sawUpdateSet: false,
                isIfOrWhile: (u === 'IF' || u === 'WHILE'),
                awaitingBody: (u === 'IF' || u === 'WHILE')
            };
        }

        for (var idx = 0; idx < tokens.length; idx++) {
            var tok = tokens[idx];

            if (tok.kind === 'go') {
                pushStatement();
                parenDepth = 0;
                controlStack.length = 0;
                prevWord = '';
                prevPrevWord = '';
                prevPunct = '';
                continue;
            }

            if (tok.kind === 'semi') {
                if (currentStmt) {
                    currentStmt.endLineNumber = tok.endLine;
                    currentStmt.endColumn = tok.endCol;
                    if (parenDepth === 0 && controlStack.length === 0 && (!currentStmt.isDdlModule || currentStmt.moduleCompleted)) {
                        pushStatement();
                        prevWord = '';
                        prevPrevWord = '';
                        prevPunct = ';';
                        continue;
                    }
                }
                prevPunct = ';';
                continue;
            }

            if (tok.kind === 'word' && tok.upper === 'ELSE' && currentStmt && currentStmt.root === 'IF' && parenDepth === 0 && controlStack.length === 0 && !currentStmt.awaitingBody) {
                currentStmt.endLineNumber = tok.endLine;
                currentStmt.endColumn = tok.endCol;
                currentStmt.awaitingBody = true;
                prevPrevWord = prevWord;
                prevWord = 'ELSE';
                prevPunct = '';
                continue;
            }

            if (parenDepth === 0 && controlStack.length === 0 && currentStmt &&
                shouldStartNewSqlStatement(currentStmt, tokens, idx, prevWord, prevPrevWord, prevPunct)) {
                pushStatement();
            }

            if (!currentStmt) {
                beginStatementFromToken(tok, idx);
            } else {
                currentStmt.endLineNumber = tok.endLine;
                currentStmt.endColumn = tok.endCol;
            }

            if (tok.kind === 'punct') {
                if (tok.upper === '(') {
                    if (parenDepth === 0 && controlStack.length === 0 && currentStmt.isDdlModule &&
                        currentStmt.seenModuleAs && currentStmt.moduleBodyMode === '' && prevWord === 'RETURN') {
                        currentStmt.moduleBodyMode = 'return_paren';
                    }
                    parenDepth++;
                } else if (tok.upper === ')' && parenDepth > 0) {
                    parenDepth--;
                    if (parenDepth === 0 && controlStack.length === 0 && currentStmt.isDdlModule &&
                        currentStmt.moduleBodyMode === 'return_paren') {
                        currentStmt.moduleCompleted = true;
                    }
                }
                prevPunct = tok.upper;
            } else if (tok.kind === 'word') {
                var w = tok.upper;
                var nextW = tokens[idx + 1] ? tokens[idx + 1].upper : '';

                if (currentStmt.isDdlModule && currentStmt.finishingCatchOnWord) {
                    currentStmt.finishingCatchOnWord = false;
                    if (w === 'CATCH' && parenDepth === 0 && controlStack.length === 0) {
                        currentStmt.moduleCompleted = true;
                    }
                } else if (currentStmt.isDdlModule && !currentStmt.seenModuleAs && parenDepth === 0 && controlStack.length === 0) {
                    if (w === 'AS' && prevWord !== 'EXECUTE' && prevWord !== 'EXEC') {
                        currentStmt.seenModuleAs = true;
                    }
                } else if (currentStmt.isDdlModule && currentStmt.seenModuleAs && currentStmt.moduleBodyMode === '' && parenDepth === 0 && controlStack.length === 0) {
                    if (w === 'BEGIN') {
                        var isModuleBeginTran = (nextW === 'TRAN' || nextW === 'TRANSACTION' || nextW === 'DISTRIBUTED' || nextW === 'DIALOG' || nextW === 'CONVERSATION');
                        currentStmt.moduleBodyMode = isModuleBeginTran ? 'other' : 'begin';
                    } else if (w !== 'RETURN') {
                        currentStmt.moduleBodyMode = 'other';
                    }
                }

                if (w === 'CASE') {
                    controlStack.push('CASE');
                } else if (w === 'BEGIN') {
                    var isBeginTran = (nextW === 'TRAN' || nextW === 'TRANSACTION' || nextW === 'DISTRIBUTED' || nextW === 'DIALOG' || nextW === 'CONVERSATION');
                    if (!isBeginTran) {
                        controlStack.push('BEGIN');
                        if (currentStmt.isDdlModule && currentStmt.awaitingCatchAfterTry) {
                            currentStmt.awaitingCatchAfterTry = false;
                        }
                    }
                    if (currentStmt.isIfOrWhile && currentStmt.awaitingBody && parenDepth === 0) {
                        currentStmt.awaitingBody = false;
                    }
                } else if (w === 'END') {
                    if (controlStack.length > 0) {
                        controlStack.pop();
                    }
                    if (currentStmt.isDdlModule && currentStmt.moduleBodyMode === 'begin' && parenDepth === 0 && controlStack.length === 0) {
                        if (nextW === 'TRY') {
                            currentStmt.awaitingCatchAfterTry = true;
                        } else if (nextW === 'CATCH') {
                            currentStmt.finishingCatchOnWord = true;
                        } else if (nextW !== 'ELSE') {
                            currentStmt.moduleCompleted = true;
                        }
                    }
                } else if (parenDepth === 0 && controlStack.length === 0) {
                    if (currentStmt.isIfOrWhile && currentStmt.awaitingBody && topLevelStarters.has(w) && w !== currentStmt.root) {
                        currentStmt.awaitingBody = false;
                        currentStmt.activeDmlKind = w;
                        if (w === 'INSERT') currentStmt.expectingInsertSource = true;
                        if (w === 'UPDATE' || w === 'MERGE') currentStmt.sawUpdateSet = false;
                    }
                    if (currentStmt.awaitingCteMain && (w === 'SELECT' || w === 'INSERT' || w === 'UPDATE' || w === 'DELETE' || w === 'MERGE')) {
                        currentStmt.awaitingCteMain = false;
                        currentStmt.activeDmlKind = w;
                        if (w === 'INSERT') currentStmt.expectingInsertSource = true;
                        if (w === 'UPDATE' || w === 'MERGE') currentStmt.sawUpdateSet = false;
                    }
                    if (currentStmt.expectingInsertSource && (w === 'VALUES' || w === 'SELECT' || w === 'EXEC' || w === 'EXECUTE' || w === 'DEFAULT')) {
                        currentStmt.expectingInsertSource = false;
                    }
                    if ((currentStmt.activeDmlKind === 'UPDATE' || currentStmt.activeDmlKind === 'MERGE') && w === 'SET') {
                        currentStmt.sawUpdateSet = true;
                    }
                }

                prevPrevWord = prevWord;
                prevWord = w;
                prevPunct = '';
            } else {
                prevPrevWord = prevWord;
                prevWord = '';
                prevPunct = '';
            }
        }

        pushStatement();
        return statements;
    }

    function comparePositions(aLine, aCol, bLine, bCol) {
        if (aLine !== bLine) return aLine - bLine;
        return aCol - bCol;
    }

    function findStatementAtCursor(statements, cursorLine, cursorCol) {
        if (!statements || statements.length === 0) return null;

        for (var i = 0; i < statements.length; i++) {
            var s = statements[i];
            if (comparePositions(cursorLine, cursorCol, s.startLineNumber, s.startColumn) >= 0 &&
                comparePositions(cursorLine, cursorCol, s.endLineNumber, s.endColumn) <= 0) {
                return s;
            }
        }

        var lineCandidates = [];
        for (var j = 0; j < statements.length; j++) {
            var st = statements[j];
            if (st.startLineNumber <= cursorLine && st.endLineNumber >= cursorLine) {
                lineCandidates.push({ index: j, stmt: st });
            }
        }
        if (lineCandidates.length === 0) return null;

        for (var k = lineCandidates.length - 1; k >= 0; k--) {
            var cand = lineCandidates[k].stmt;
            if (cand.startLineNumber === cursorLine && cursorCol < cand.startColumn) {
                var prevCand = k > 0 ? lineCandidates[k - 1].stmt : null;
                if (!prevCand || comparePositions(cursorLine, cursorCol, prevCand.endLineNumber, prevCand.endColumn) > 0) {
                    return cand;
                }
            }
        }

        for (var m = lineCandidates.length - 1; m >= 0; m--) {
            var tailStmt = lineCandidates[m].stmt;
            if (tailStmt.endLineNumber === cursorLine && cursorCol >= tailStmt.endColumn) {
                var nextCand = (m + 1 < lineCandidates.length) ? lineCandidates[m + 1].stmt : null;
                if (!nextCand || comparePositions(cursorLine, cursorCol, nextCand.startLineNumber, nextCand.startColumn) < 0) {
                    return tailStmt;
                }
            }
        }

        return null;
    }

    function statementSharesLineWithAnother(statements, target) {
        for (var i = 0; i < statements.length; i++) {
            var s = statements[i];
            if (s === target) continue;
            if (s.endLineNumber === target.startLineNumber || s.startLineNumber === target.endLineNumber) {
                return true;
            }
        }
        return false;
    }

    window.parseSqlStatementsForExecution = parseSqlStatementsForExecution;

    window.splitSqlStatementsForFormatting = function (code) {
        if (!code || !code.trim()) return [];
        var lines = code.split(/\r?\n/);
        var model = {
            getLineCount: function () { return lines.length; },
            getLineContent: function (ln) { return lines[ln - 1] || ''; }
        };

        var statements = parseSqlStatementsForExecution(model);
        if (!statements || statements.length === 0) {
            return [{ kind: 'raw', text: code, leadingComments: [], hadBlankBefore: false }];
        }

        function sliceLinesRange(sl, sc, el, ec) {
            if (sl > el || (sl === el && sc >= ec)) return '';
            if (sl === el) {
                return (lines[sl - 1] || '').slice(sc - 1, ec - 1);
            }
            var parts = [];
            for (var ln = sl; ln <= el; ln++) {
                var lnStr = lines[ln - 1] || '';
                if (ln === sl) parts.push(lnStr.slice(sc - 1));
                else if (ln === el) parts.push(lnStr.slice(0, ec - 1));
                else parts.push(lnStr);
            }
            return parts.join('\n');
        }

        function splitGapItems(gapText, stripLeadingTail, stripTrailingLineBreak) {
            if (!gapText) return { items: [], trailingBlank: false };
            var gLines = gapText.split(/\r?\n/);
            if (stripLeadingTail && gLines.length > 0 && !gLines[0].trim()) {
                gLines.shift();
            }
            if (stripTrailingLineBreak && gLines.length > 0 && gLines[gLines.length - 1] === '') {
                gLines.pop();
            }
            var items = [];
            var commentBuf = [];
            var pendingBlank = false;
            var inBlockCmt = false;

            function flushCommentBuf(trailingBlankAfterBuf) {
                if (commentBuf.length === 0) return;
                items.push({
                    kind: 'comment',
                    text: commentBuf.join('\n'),
                    hadBlankBefore: items.length === 0 ? pendingBlank : false,
                    followedByBlank: trailingBlankAfterBuf
                });
                commentBuf = [];
                pendingBlank = false;
            }

            for (var gi = 0; gi < gLines.length; gi++) {
                var rawLine = gLines[gi];
                var tr = rawLine.trim();

                if (inBlockCmt) {
                    commentBuf.push(rawLine.trimEnd());
                    if (tr.indexOf('*/') >= 0) {
                        inBlockCmt = false;
                    }
                    continue;
                }

                if (!tr) {
                    if (commentBuf.length > 0) {
                        flushCommentBuf(true);
                    }
                    pendingBlank = true;
                    continue;
                }

                var goMatch = tr.match(/^(GO(?:\s+\d+)?)(\s*(?:--.*)?)?$/i);
                if (goMatch) {
                    flushCommentBuf(pendingBlank);
                    var goText = 'GO' + goMatch[1].slice(2).replace(/\s+/g, ' ') + (goMatch[2] ? goMatch[2] : '');
                    items.push({ kind: 'go', text: goText.trim(), hadBlankBefore: true });
                    pendingBlank = false;
                    continue;
                }

                commentBuf.push(rawLine.trimEnd());
                if (tr.indexOf('/*') === 0 && tr.indexOf('*/') < 0) {
                    inBlockCmt = true;
                }
            }

            flushCommentBuf(false);
            return { items: items, trailingBlank: pendingBlank };
        }

        var output = [];
        var cursorLine = 1;
        var cursorCol = 1;

        for (var idx = 0; idx < statements.length; idx++) {
            var st = statements[idx];
            var gapText = sliceLinesRange(cursorLine, cursorCol, st.startLineNumber, st.startColumn);
            var parsedGap = splitGapItems(gapText, cursorCol > 1, st.startColumn === 1);
            var leadingComments = [];
            var hadBlankBeforeStmt = parsedGap.trailingBlank;

            for (var g = 0; g < parsedGap.items.length; g++) {
                var gItem = parsedGap.items[g];
                var isLastBeforeStmt = (g === parsedGap.items.length - 1);
                if (isLastBeforeStmt && gItem.kind === 'comment' && !gItem.followedByBlank) {
                    leadingComments = gItem.text.split(/\r?\n/);
                    hadBlankBeforeStmt = gItem.hadBlankBefore;
                } else {
                    output.push(gItem);
                }
            }

            var endLine = st.endLineNumber;
            var endCol = st.endColumn;
            var trailingInlineComment = '';
            var sharesEndLineWithNext = (idx + 1 < statements.length && statements[idx + 1].startLineNumber === endLine);
            if (!sharesEndLineWithNext) {
                var tailOnEndLine = (lines[endLine - 1] || '').slice(endCol - 1);
                var tailTrim = tailOnEndLine.trim();
                if (tailTrim && (/^--/.test(tailTrim) || (/^\/\*[\s\S]*\*\/$/.test(tailTrim)))) {
                    trailingInlineComment = tailTrim;
                    cursorLine = endLine + 1;
                    cursorCol = 1;
                } else {
                    cursorLine = endLine;
                    cursorCol = endCol;
                }
            } else {
                cursorLine = endLine;
                cursorCol = endCol;
            }

            var stmtText = sliceLinesRange(st.startLineNumber, st.startColumn, endLine, endCol);
            output.push({
                kind: 'stmt',
                text: stmtText,
                leadingComments: leadingComments,
                trailingInlineComment: trailingInlineComment,
                hadBlankBefore: hadBlankBeforeStmt
            });
        }

        var eofGap = sliceLinesRange(cursorLine, cursorCol, lines.length, (lines[lines.length - 1] || '').length + 1);
        var eofParsed = splitGapItems(eofGap, cursorCol > 1, false);
        for (var eg = 0; eg < eofParsed.items.length; eg++) {
            output.push(eofParsed.items[eg]);
        }

        return output;
    };

    window.getQueryBlockExecutionInput = function (editorOrId) {
        try {
            var editor = resolveQueryEditor(editorOrId);
            if (!editor) return null;

            var model = editor.getModel();
            if (!model) return null;

            var fullText = model.getValue() || '';
            var selection = editor.getSelection();
            if (selection && !selection.isEmpty()) {
                var selectedText = model.getValueInRange(selection) || '';
                if (!selectedText.trim()) {
                    return { shouldExecute: false };
                }
                var selSingleLinePartial = selection.startLineNumber === selection.endLineNumber &&
                    selection.startColumn > 1;
                return {
                    shouldExecute: true,
                    isSelection: true,
                    isWholeLine: !selSingleLinePartial,
                    fullText: fullText,
                    queryText: selectedText,
                    startLineNumber: selection.startLineNumber,
                    startColumn: selection.startColumn,
                    endLineNumber: selection.endLineNumber,
                    endColumn: selection.endColumn
                };
            }

            var position = editor.getPosition();
            if (!position) return { shouldExecute: false };

            var curLineText = model.getLineContent(position.lineNumber) || '';
            if (!curLineText.trim()) {
                return { shouldExecute: false };
            }

            var statements = parseSqlStatementsForExecution(model);
            var matched = findStatementAtCursor(statements, position.lineNumber, position.column);
            if (!matched) {
                return { shouldExecute: false };
            }

            var blockText = model.getValueInRange(matched) || '';
            if (!blockText.trim()) {
                return { shouldExecute: false };
            }

            var sharesLine = statementSharesLineWithAnother(statements, matched);
            return {
                shouldExecute: true,
                isSelection: false,
                isWholeLine: !sharesLine,
                fullText: fullText,
                queryText: blockText,
                startLineNumber: matched.startLineNumber,
                startColumn: matched.startColumn,
                endLineNumber: matched.endLineNumber,
                endColumn: matched.endColumn
            };
        } catch (e) {
            return null;
        }
    };

    window.flashExecutedQueryBlock = function (editorOrId, rangeInfo) {
        try {
            var editor = resolveQueryEditor(editorOrId);
            if (!editor || !rangeInfo || typeof monaco === 'undefined') return;

            if (editor.__queryBlockFlashTimer) {
                clearTimeout(editor.__queryBlockFlashTimer);
                editor.__queryBlockFlashTimer = null;
            }

            var prevIds = editor.__queryBlockFlashDecorations || [];
            var range = new monaco.Range(
                rangeInfo.startLineNumber,
                rangeInfo.startColumn || 1,
                rangeInfo.endLineNumber,
                rangeInfo.endColumn || 1
            );

            editor.__queryBlockFlashDecorations = editor.deltaDecorations(prevIds, [{
                range: range,
                options: {
                    isWholeLine: rangeInfo.isWholeLine !== false,
                    className: 'executed-query-block-flash',
                    stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges
                }
            }]);

            editor.__queryBlockFlashTimer = setTimeout(function () {
                try {
                    if (editor.__queryBlockFlashDecorations) {
                        editor.__queryBlockFlashDecorations = editor.deltaDecorations(editor.__queryBlockFlashDecorations, []);
                    }
                } catch (err) { }
                editor.__queryBlockFlashTimer = null;
            }, 680);
        } catch (e) { }
    };

    window.attachQueryBlockExecutor = function (editor) {
        if (!editor || !isQueryRunnerEditor(editor)) return;
        if (typeof monaco === 'undefined' || !monaco.KeyMod || !monaco.KeyCode) return;

        if (!editor.getAction('execute-query-block')) {
            try {
                editor.addAction({
                    id: 'execute-query-block',
                    label: 'Execute Query Block (Ctrl+Enter)',
                    keybindings: [
                        monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter
                    ],
                    precondition: 'editorTextFocus',
                    contextMenuGroupId: 'navigation',
                    contextMenuOrder: 1,
                    run: function (ed) {
                        var block = window.getQueryBlockExecutionInput(ed);
                        if (!block || !block.shouldExecute) {
                            return;
                        }
                        if (window.globalShortcuts && window.globalShortcuts.queryRunnerInstance) {
                            window.flashExecutedQueryBlock(ed, block);
                            window.globalShortcuts.queryRunnerInstance
                                .invokeMethodAsync(
                                    'ExecuteQueryBlockFromShortcut',
                                    block.queryText,
                                    block.fullText,
                                    Math.max(0, block.startLineNumber - 1)
                                )
                                .catch(function () { });
                        }
                    }
                });
            } catch (e) { }
        }
    };

    var INSERT_PAIR_MAX_LINES = 5000;
    var INSERT_PAIR_MAX_CHARS = 250000;
    var INSERT_PAIR_MAX_ROWS_PARSE = 300;
    var INSERT_PAIR_MAX_ROWS_DECORATE = 200;

    function comparePos(lineA, colA, lineB, colB) {
        if (lineA !== lineB) return lineA - lineB;
        return colA - colB;
    }

    function isPosInsideSpan(pos, span) {
        if (!pos || !span) return false;
        return comparePos(pos.lineNumber, pos.column, span.startLineNumber, span.startColumn) >= 0 &&
               comparePos(pos.lineNumber, pos.column, span.endLineNumber, span.endColumn) <= 0;
    }

    function makeSlotFromTokenSlice(firstTok, lastTok, hitStartLine, hitStartCol, hitEndLine, hitEndCol) {
        var range = (firstTok && lastTok) ? {
            startLineNumber: firstTok.startLine,
            startColumn: firstTok.startCol,
            endLineNumber: lastTok.endLine,
            endColumn: lastTok.endCol
        } : null;

        if (comparePos(hitEndLine, hitEndCol, hitStartLine, hitStartCol) < 0) {
            hitEndLine = hitStartLine;
            hitEndCol = hitStartCol;
        }

        return {
            range: range,
            hitRange: {
                startLineNumber: hitStartLine,
                startColumn: hitStartCol,
                endLineNumber: hitEndLine,
                endColumn: hitEndCol
            }
        };
    }

    function skipMatchedParens(tokens, openIdx) {
        if (openIdx >= tokens.length || !(tokens[openIdx].kind === 'punct' && tokens[openIdx].upper === '(')) {
            return openIdx;
        }
        var depth = 0;
        for (var i = openIdx; i < tokens.length; i++) {
            var tok = tokens[i];
            if (tok.kind === 'go') return i;
            if (tok.kind === 'punct' && tok.upper === '(') depth++;
            else if (tok.kind === 'punct' && tok.upper === ')') {
                depth--;
                if (depth === 0) return i + 1;
            }
        }
        return tokens.length;
    }

    function parseParenSlotList(tokens, openIdx) {
        var openTok = tokens[openIdx];
        if (!openTok || openTok.kind !== 'punct' || openTok.upper !== '(') {
            return null;
        }

        var slots = [];
        var depth = 1;
        var slotFirstTok = null;
        var slotLastTok = null;
        var hitStartLine = openTok.endLine;
        var hitStartCol = openTok.endCol;

        for (var i = openIdx + 1; i < tokens.length; i++) {
            var tok = tokens[i];
            if (tok.kind === 'go' || (depth === 1 && tok.kind === 'semi')) {
                var abortEndLine = slotLastTok ? slotLastTok.endLine : tok.startLine;
                var abortEndCol = slotLastTok ? slotLastTok.endCol : tok.startCol;
                if (slotFirstTok || slots.length > 0) {
                    slots.push(makeSlotFromTokenSlice(slotFirstTok, slotLastTok, hitStartLine, hitStartCol, abortEndLine, abortEndCol));
                }
                return { slots: slots, nextIdx: i, closed: false };
            }

            if (tok.kind === 'punct' && tok.upper === '(') {
                if (!slotFirstTok) slotFirstTok = tok;
                slotLastTok = tok;
                depth++;
                continue;
            }

            if (tok.kind === 'punct' && tok.upper === ')') {
                depth--;
                if (depth === 0) {
                    if (slotFirstTok || slots.length > 0) {
                        slots.push(makeSlotFromTokenSlice(slotFirstTok, slotLastTok, hitStartLine, hitStartCol, tok.startLine, tok.startCol));
                    }
                    return { slots: slots, nextIdx: i + 1, closed: true };
                }
                if (!slotFirstTok) slotFirstTok = tok;
                slotLastTok = tok;
                continue;
            }

            if (tok.kind === 'punct' && tok.upper === ',' && depth === 1) {
                slots.push(makeSlotFromTokenSlice(slotFirstTok, slotLastTok, hitStartLine, hitStartCol, tok.startLine, tok.startCol));
                slotFirstTok = null;
                slotLastTok = null;
                hitStartLine = tok.endLine;
                hitStartCol = tok.endCol;
                continue;
            }

            if (!slotFirstTok) slotFirstTok = tok;
            slotLastTok = tok;
        }

        if (slotFirstTok || slots.length > 0) {
            var eofEndLine = slotLastTok ? slotLastTok.endLine : hitStartLine;
            var eofEndCol = slotLastTok ? slotLastTok.endCol : hitStartCol;
            slots.push(makeSlotFromTokenSlice(slotFirstTok, slotLastTok, hitStartLine, hitStartCol, eofEndLine, eofEndCol));
        }
        return { slots: slots, nextIdx: tokens.length, closed: false };
    }

    var selectTerminatorWords = new Set([
        'INTO', 'FROM', 'WHERE', 'GROUP', 'HAVING', 'WINDOW', 'ORDER',
        'FOR', 'OPTION', 'UNION', 'EXCEPT', 'INTERSECT'
    ]);

    function isWildcardTokenStream(itemTokens) {
        if (!itemTokens || itemTokens.length === 0) return false;
        if (itemTokens.length === 1 && itemTokens[0].kind === 'punct' && itemTokens[0].upper === '*') return true;
        var last = itemTokens[itemTokens.length - 1];
        var prev = itemTokens[itemTokens.length - 2];
        return !!(last && prev && last.kind === 'punct' && last.upper === '*' && prev.kind === 'punct' && prev.upper === '.');
    }

    function parseSelectProjectionSlotList(tokens, selectIdx) {
        var selTok = tokens[selectIdx];
        if (!selTok || selTok.kind !== 'word' || selTok.upper !== 'SELECT') {
            return null;
        }

        var i = selectIdx + 1;
        if (i < tokens.length && tokens[i].kind === 'word' && (tokens[i].upper === 'ALL' || tokens[i].upper === 'DISTINCT')) {
            i++;
        }
        if (i < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'TOP') {
            i++;
            if (i < tokens.length && tokens[i].kind === 'punct' && tokens[i].upper === '(') {
                i = skipMatchedParens(tokens, i);
            } else if (i < tokens.length) {
                i++;
            }
            if (i < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'PERCENT') {
                i++;
            }
            if (i + 1 < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'WITH' &&
                tokens[i + 1].kind === 'word' && tokens[i + 1].upper === 'TIES') {
                i += 2;
            }
        }

        if (i >= tokens.length) return null;

        var slots = [];
        var depth = 0;
        var itemTokens = [];
        var prevBoundTok = tokens[i - 1];
        var hitStartLine = prevBoundTok ? prevBoundTok.endLine : selTok.endLine;
        var hitStartCol = prevBoundTok ? prevBoundTok.endCol : selTok.endCol;

        for (; i < tokens.length; i++) {
            var tok = tokens[i];
            if (tok.kind === 'go' || (depth === 0 && tok.kind === 'semi')) {
                break;
            }
            if (depth === 0 && tok.kind === 'punct' && tok.upper === ')') {
                break;
            }
            if (depth === 0 && tok.kind === 'word' && (selectTerminatorWords.has(tok.upper) || topLevelStarters.has(tok.upper))) {
                break;
            }

            if (tok.kind === 'punct' && tok.upper === '(') {
                depth++;
                itemTokens.push(tok);
                continue;
            }
            if (tok.kind === 'punct' && tok.upper === ')' && depth > 0) {
                depth--;
                itemTokens.push(tok);
                continue;
            }

            if (tok.kind === 'punct' && tok.upper === ',' && depth === 0) {
                if (isWildcardTokenStream(itemTokens)) {
                    return { slots: [], nextIdx: i, hasWildcard: true };
                }
                var fTok = itemTokens.length > 0 ? itemTokens[0] : null;
                var lTok = itemTokens.length > 0 ? itemTokens[itemTokens.length - 1] : null;
                slots.push(makeSlotFromTokenSlice(fTok, lTok, hitStartLine, hitStartCol, tok.startLine, tok.startCol));
                itemTokens = [];
                hitStartLine = tok.endLine;
                hitStartCol = tok.endCol;
                continue;
            }

            itemTokens.push(tok);
        }

        if (isWildcardTokenStream(itemTokens)) {
            return { slots: [], nextIdx: i, hasWildcard: true };
        }

        if (itemTokens.length > 0) {
            var first = itemTokens[0];
            var last = itemTokens[itemTokens.length - 1];
            slots.push(makeSlotFromTokenSlice(first, last, hitStartLine, hitStartCol, last.endLine, last.endCol));
        } else if (slots.length > 0) {
            var stopTok = i < tokens.length ? tokens[i] : null;
            var emptyEndLine = stopTok ? stopTok.startLine : hitStartLine;
            var emptyEndCol = stopTok ? stopTok.startCol : hitStartCol;
            slots.push(makeSlotFromTokenSlice(null, null, hitStartLine, hitStartCol, emptyEndLine, emptyEndCol));
        }

        return { slots: slots, nextIdx: i, hasWildcard: false };
    }

    function parseInsertPairGroupAt(tokens, insertIdx) {
        var insertTok = tokens[insertIdx];
        if (!insertTok || insertTok.kind !== 'word' || insertTok.upper !== 'INSERT') return null;

        var prevTok = insertIdx > 0 ? tokens[insertIdx - 1] : null;
        if (prevTok && prevTok.kind === 'punct' && prevTok.upper === '.') return null;

        var isMergeInsert = !!(prevTok && prevTok.kind === 'word' && prevTok.upper === 'THEN');
        var i = insertIdx + 1;

        if (!isMergeInsert) {
            if (i < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'TOP') {
                i++;
                if (i < tokens.length && tokens[i].kind === 'punct' && tokens[i].upper === '(') {
                    i = skipMatchedParens(tokens, i);
                } else if (i < tokens.length) {
                    i++;
                }
                if (i < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'PERCENT') {
                    i++;
                }
            }
            if (i < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'INTO') {
                i++;
            }
            // Skip target table identifier (e.g. dbo.Orders, [db].[dbo].[Orders], @tbl)
            var consumedTarget = false;
            while (i < tokens.length) {
                var tt = tokens[i];
                if (tt.kind === 'ident' || (tt.kind === 'word' && tt.upper !== 'WITH' && tt.upper !== 'OUTPUT' && tt.upper !== 'VALUES' && tt.upper !== 'SELECT' && tt.upper !== 'DEFAULT')) {
                    consumedTarget = true;
                    i++;
                    if (i < tokens.length && tokens[i].kind === 'punct' && tokens[i].upper === '(' &&
                        (tt.upper === 'OPENQUERY' || tt.upper === 'OPENROWSET')) {
                        i = skipMatchedParens(tokens, i);
                    }
                    while (i < tokens.length && tokens[i].kind === 'punct' && tokens[i].upper === '.') {
                        i++;
                        if (i < tokens.length && (tokens[i].kind === 'word' || tokens[i].kind === 'ident')) {
                            i++;
                        }
                    }
                    break;
                }
                break;
            }
            if (!consumedTarget) return null;

            // Skip optional table hints e.g. WITH (ROWLOCK)
            if (i + 1 < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'WITH' &&
                tokens[i + 1].kind === 'punct' && tokens[i + 1].upper === '(') {
                i = skipMatchedParens(tokens, i + 1);
            }
        }

        if (i >= tokens.length || !(tokens[i].kind === 'punct' && tokens[i].upper === '(')) {
            return null;
        }

        var headerParsed = parseParenSlotList(tokens, i);
        if (!headerParsed || headerParsed.slots.length === 0) {
            return null;
        }
        i = headerParsed.nextIdx;

        // Advance past optional OUTPUT ... [INTO ...] clause until VALUES / SELECT
        if (i < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'OUTPUT') {
            i++;
            var outDepth = 0;
            while (i < tokens.length) {
                var ot = tokens[i];
                if (ot.kind === 'go' || (outDepth === 0 && ot.kind === 'semi')) return null;
                if (ot.kind === 'punct' && ot.upper === '(') outDepth++;
                else if (ot.kind === 'punct' && ot.upper === ')' && outDepth > 0) outDepth--;
                else if (outDepth === 0 && ot.kind === 'word') {
                    if (ot.upper === 'VALUES' || ot.upper === 'SELECT' || ot.upper === 'DEFAULT' || ot.upper === 'EXEC' || ot.upper === 'EXECUTE') {
                        break;
                    }
                }
                i++;
            }
        }

        if (i >= tokens.length) return null;

        var targetGroups = [];
        var kw = tokens[i];

        if (kw.kind === 'word' && kw.upper === 'VALUES') {
            i++;
            while (i < tokens.length && targetGroups.length < INSERT_PAIR_MAX_ROWS_PARSE) {
                if (!(tokens[i].kind === 'punct' && tokens[i].upper === '(')) break;
                var rowParsed = parseParenSlotList(tokens, i);
                if (!rowParsed) break;
                targetGroups.push(rowParsed.slots);
                i = rowParsed.nextIdx;
                if (!rowParsed.closed) break;
                if (i < tokens.length && tokens[i].kind === 'punct' && tokens[i].upper === ',') {
                    i++;
                    continue;
                }
                break;
            }
        } else if (!isMergeInsert && (
            (kw.kind === 'word' && kw.upper === 'SELECT') ||
            (kw.kind === 'punct' && kw.upper === '(' && i + 1 < tokens.length && tokens[i + 1].kind === 'word' && tokens[i + 1].upper === 'SELECT')
        )) {
            if (kw.kind === 'punct' && kw.upper === '(') i++;
            while (i < tokens.length && targetGroups.length < INSERT_PAIR_MAX_ROWS_PARSE) {
                if (!(tokens[i].kind === 'word' && tokens[i].upper === 'SELECT')) break;
                var selParsed = parseSelectProjectionSlotList(tokens, i);
                if (!selParsed || selParsed.hasWildcard || selParsed.slots.length === 0) break;
                targetGroups.push(selParsed.slots);
                i = selParsed.nextIdx;

                // Advance past FROM/WHERE/GROUP/HAVING to check for chained UNION/INTERSECT/EXCEPT SELECT
                var sDepth = 0;
                var foundSetSelect = false;
                while (i < tokens.length) {
                    var st = tokens[i];
                    if (st.kind === 'go' || (sDepth === 0 && st.kind === 'semi')) break;
                    if (st.kind === 'punct' && st.upper === '(') { sDepth++; i++; continue; }
                    if (st.kind === 'punct' && st.upper === ')' && sDepth > 0) { sDepth--; i++; continue; }
                    if (sDepth === 0 && st.kind === 'word') {
                        if (setJoinOpWords.has(st.upper)) {
                            i++;
                            if (i < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'ALL') i++;
                            if (i < tokens.length && tokens[i].kind === 'punct' && tokens[i].upper === '(' &&
                                i + 1 < tokens.length && tokens[i + 1].kind === 'word' && tokens[i + 1].upper === 'SELECT') {
                                i++;
                            }
                            if (i < tokens.length && tokens[i].kind === 'word' && tokens[i].upper === 'SELECT') {
                                foundSetSelect = true;
                            }
                            break;
                        }
                        if (topLevelStarters.has(st.upper)) break;
                    }
                    i++;
                }
                if (!foundSetSelect) break;
            }
        }

        if (targetGroups.length === 0) return null;

        return {
            headerSlots: headerParsed.slots,
            targetGroups: targetGroups,
            nextIdx: i
        };
    }

    function parseAllInsertPairGroups(model) {
        if (!model) return [];
        if (typeof model.getLineCount === 'function' && model.getLineCount() > INSERT_PAIR_MAX_LINES) return [];
        if (typeof model.getValueLength === 'function' && model.getValueLength() > INSERT_PAIR_MAX_CHARS) return [];

        var tokens = tokenizeSqlModelForExecution(model);
        var groups = [];
        for (var idx = 0; idx < tokens.length; idx++) {
            var tok = tokens[idx];
            if (tok.kind === 'word' && tok.upper === 'INSERT') {
                var parsed = parseInsertPairGroupAt(tokens, idx);
                if (parsed) {
                    groups.push({
                        headerSlots: parsed.headerSlots,
                        targetGroups: parsed.targetGroups
                    });
                    if (parsed.nextIdx > idx + 1) {
                        idx = parsed.nextIdx - 1;
                    }
                }
            }
        }
        return groups;
    }

    function findSlotIndexAtPosition(slots, pos) {
        for (var i = 0; i < slots.length; i++) {
            if (isPosInsideSpan(pos, slots[i].hitRange)) {
                return i;
            }
        }
        return -1;
    }

    function findActiveInsertPairMatch(groups, selection) {
        if (!groups || groups.length === 0 || !selection) return null;

        var startPos = { lineNumber: selection.startLineNumber, column: selection.startColumn };
        var endPos = { lineNumber: selection.endLineNumber, column: selection.endColumn };
        var isEmptySelection = (startPos.lineNumber === endPos.lineNumber && startPos.column === endPos.column);

        for (var gIdx = 0; gIdx < groups.length; gIdx++) {
            var group = groups[gIdx];

            // 1. Check header column list
            var hStartIdx = findSlotIndexAtPosition(group.headerSlots, startPos);
            if (hStartIdx >= 0) {
                var hEndIdx = isEmptySelection ? hStartIdx : findSlotIndexAtPosition(group.headerSlots, endPos);
                if (hEndIdx !== hStartIdx) return null;

                var counterparts = [];
                for (var rIdx = 0; rIdx < group.targetGroups.length && rIdx < INSERT_PAIR_MAX_ROWS_DECORATE; rIdx++) {
                    var row = group.targetGroups[rIdx];
                    if (hStartIdx < row.length && row[hStartIdx].range) {
                        counterparts.push(row[hStartIdx].range);
                    }
                }
                if (counterparts.length === 0) return null;

                return {
                    currentRange: isEmptySelection ? group.headerSlots[hStartIdx].range : null,
                    counterpartRanges: counterparts,
                    slotIndex: hStartIdx,
                    sourceKind: 'header'
                };
            }

            // 2. Check VALUES rows / SELECT projections
            for (var tIdx = 0; tIdx < group.targetGroups.length; tIdx++) {
                var rowSlots = group.targetGroups[tIdx];
                var vStartIdx = findSlotIndexAtPosition(rowSlots, startPos);
                if (vStartIdx >= 0) {
                    var vEndIdx = isEmptySelection ? vStartIdx : findSlotIndexAtPosition(rowSlots, endPos);
                    if (vEndIdx !== vStartIdx) return null;
                    if (vStartIdx >= group.headerSlots.length || !group.headerSlots[vStartIdx].range) return null;

                    return {
                        currentRange: isEmptySelection ? rowSlots[vStartIdx].range : null,
                        counterpartRanges: [group.headerSlots[vStartIdx].range],
                        slotIndex: vStartIdx,
                        sourceKind: 'value'
                    };
                }
            }
        }

        return null;
    }

    window.computeInsertPairHighlightForTest = function (model, selection) {
        var groups = parseAllInsertPairGroups(model);
        return findActiveInsertPairMatch(groups, selection);
    };

    window.attachInsertPairHighlighter = function (editor) {
        if (!editor || !isQueryRunnerEditor(editor)) return;
        if (editor.__insertPairHighlighterAttached) return;
        if (typeof monaco === 'undefined' || !monaco.Range) return;
        editor.__insertPairHighlighterAttached = true;

        function clearDecorations() {
            try {
                if (editor.__insertPairDecorations && editor.__insertPairDecorations.length > 0) {
                    editor.__insertPairDecorations = editor.deltaDecorations(editor.__insertPairDecorations, []);
                }
            } catch (e) { }
        }

        function refreshHighlights() {
            try {
                var model = editor.getModel();
                if (!model || (typeof model.getLanguageId === 'function' && model.getLanguageId() !== 'sql')) {
                    clearDecorations();
                    return;
                }

                var selection = editor.getSelection();
                if (!selection) {
                    clearDecorations();
                    return;
                }

                var modelUri = model.uri ? model.uri.toString() : '';
                var versionId = typeof model.getVersionId === 'function' ? model.getVersionId() : -1;
                var cache = editor.__insertPairCache;
                if (!cache || cache.modelUri !== modelUri || cache.versionId !== versionId) {
                    cache = {
                        modelUri: modelUri,
                        versionId: versionId,
                        groups: parseAllInsertPairGroups(model)
                    };
                    editor.__insertPairCache = cache;
                }

                var match = findActiveInsertPairMatch(cache.groups, selection);
                if (!match) {
                    clearDecorations();
                    return;
                }

                var nextDecorations = [];
                if (match.currentRange) {
                    nextDecorations.push({
                        range: new monaco.Range(
                            match.currentRange.startLineNumber,
                            match.currentRange.startColumn,
                            match.currentRange.endLineNumber,
                            match.currentRange.endColumn
                        ),
                        options: {
                            inlineClassName: 'insert-pair-highlight-current',
                            stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges
                        }
                    });
                }

                for (var i = 0; i < match.counterpartRanges.length; i++) {
                    var cr = match.counterpartRanges[i];
                    nextDecorations.push({
                        range: new monaco.Range(cr.startLineNumber, cr.startColumn, cr.endLineNumber, cr.endColumn),
                        options: {
                            inlineClassName: 'insert-pair-highlight-counterpart',
                            stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges
                        }
                    });
                }

                var prev = editor.__insertPairDecorations || [];
                editor.__insertPairDecorations = editor.deltaDecorations(prev, nextDecorations);
            } catch (e) {
                clearDecorations();
            }
        }

        function scheduleRefresh() {
            if (editor.__insertPairDebounceTimer) {
                clearTimeout(editor.__insertPairDebounceTimer);
            }
            editor.__insertPairDebounceTimer = setTimeout(function () {
                editor.__insertPairDebounceTimer = null;
                refreshHighlights();
            }, 45);
        }

        if (typeof editor.onDidCursorSelectionChanged === 'function' || typeof editor.onDidChangeCursorSelection === 'function') {
            (editor.onDidChangeCursorSelection || editor.onDidCursorSelectionChanged).call(editor, function () {
                scheduleRefresh();
            });
        }

        if (typeof editor.onDidChangeModelContent === 'function') {
            editor.onDidChangeModelContent(function () {
                editor.__insertPairCache = null;
                scheduleRefresh();
            });
        }

        if (typeof editor.onDidChangeModel === 'function') {
            editor.onDidChangeModel(function () {
                editor.__insertPairCache = null;
                clearDecorations();
                scheduleRefresh();
            });
        }

        if (typeof editor.onDidFocusEditorText === 'function') {
            editor.onDidFocusEditorText(function () {
                refreshHighlights();
            });
        }

        if (typeof editor.onDidBlurEditorText === 'function') {
            editor.onDidBlurEditorText(function () {
                if (editor.__insertPairDebounceTimer) {
                    clearTimeout(editor.__insertPairDebounceTimer);
                    editor.__insertPairDebounceTimer = null;
                }
                clearDecorations();
            });
        }

        if (typeof editor.onDidDispose === 'function') {
            editor.onDidDispose(function () {
                if (editor.__insertPairDebounceTimer) {
                    clearTimeout(editor.__insertPairDebounceTimer);
                    editor.__insertPairDebounceTimer = null;
                }
                editor.__insertPairCache = null;
                editor.__insertPairDecorations = null;
            });
        }
    };
})();

window.updateSqlAutocompleteData = (tables, views, columns, sps, functions) => {
    window.sqlTables = tables || window.sqlTables;
    window.sqlViews = views || window.sqlViews;
    window.sqlColumns = columns || window.sqlColumns;
    window.sqlSps = sps || window.sqlSps;
    window.sqlFunctions = functions || window.sqlFunctions;
};

window.updateSqlSynonyms = (synonyms) => {
    window.sqlSynonyms = Array.isArray(synonyms) ? synonyms : [];
};

window.updateSqlSnippets = (snippets) => {
    window.sqlSnippets = snippets || [];
};

window.ensureSqlFormattingProviderRegistered = function () {
    if (window.sqlFormattingProviderRegistered) return;
    if (typeof monaco === 'undefined' || !monaco.languages) return;
    window.sqlFormattingProviderRegistered = true;

    if (typeof monaco.languages.registerDocumentFormattingEditProvider === 'function') {
        monaco.languages.registerDocumentFormattingEditProvider('sql', {
            provideDocumentFormattingEdits: async function (model) {
                var fullText = model.getValue();
                if (!fullText || !fullText.trim()) return [];
                var ed = findEditorByModel(model);
                var check = await validateSqlBeforeFormattingAsync(ed, model, fullText, 1, 1, false);
                if (!check.valid) return [];
                var formatted = window.formatSql(fullText);
                return [{
                    range: model.getFullModelRange(),
                    text: formatted
                }];
            }
        });
    }
    if (typeof monaco.languages.registerDocumentRangeFormattingEditProvider === 'function') {
        monaco.languages.registerDocumentRangeFormattingEditProvider('sql', {
            provideDocumentRangeFormattingEdits: async function (model, range) {
                var selText = model.getValueInRange(range);
                if (!selText || !selText.trim()) return [];
                var ed = findEditorByModel(model);
                var check = await validateSqlBeforeFormattingAsync(ed, model, selText, range.startLineNumber, range.startColumn, true);
                if (!check.valid) return [];
                var formatted = window.formatSql(selText);
                return [{
                    range: range,
                    text: formatted
                }];
            }
        });
    }
};

window.registerSqlAutocomplete = (tables, views, columns, sps, functions, dotNetHelper) => {
    if (functions && typeof functions.invokeMethodAsync === 'function') {
        dotNetHelper = functions;
        functions = null;
    }
    window.sqlDotNetHelper = dotNetHelper || window.sqlDotNetHelper;
    window.updateSqlAutocompleteData(tables, views, columns, sps, functions);
    if (window.sqlAutocompleteRegistered) return;

    if (typeof monaco === 'undefined' || typeof monaco.languages === 'undefined') {
        return;
    }

    window.sqlAutocompleteRegistered = true;
    window.ensureSqlFormattingProviderRegistered();

    var systemProcedures = [
        {
            name: 'sp_helptext',
            fullName: 'sp_helptext',
            snippet: "sp_helptext '$1'",
            triggerSuggest: true,
            detail: 'System Stored Procedure',
            doc: 'Displays the definition of a user-defined rule, default, unencrypted stored procedure, user-defined function, trigger, computed column, CHECK constraint, view, or system object.'
        },
        {
            name: 'sp_help',
            fullName: 'sp_help',
            snippet: "sp_help '$1'",
            triggerSuggest: true,
            detail: 'System Stored Procedure',
            doc: 'Reports information about a database object, a user-defined data type, or a data type.'
        },
        {
            name: 'sp_spaceused',
            fullName: 'sp_spaceused',
            snippet: "sp_spaceused '$1'",
            triggerSuggest: true,
            detail: 'System Stored Procedure',
            doc: 'Displays the number of rows, disk space reserved, and disk space used by a table, indexed view, or Service Broker queue.'
        },
        {
            name: 'sp_who2',
            fullName: 'sp_who2',
            snippet: "sp_who2",
            triggerSuggest: false,
            detail: 'System Stored Procedure',
            doc: 'Provides information about current SQL Server users, sessions, and processes.'
        },
        {
            name: 'sp_columns',
            fullName: 'sp_columns',
            snippet: "sp_columns '$1'",
            triggerSuggest: true,
            detail: 'System Stored Procedure',
            doc: 'Returns column information for the specified tables or views.'
        }
    ];

    function getSpHelptextContext(model, position) {
        var lineContent = model.getLineContent(position.lineNumber);
        var col = position.column;
        var textBeforeCursor = lineContent.substring(0, col - 1);

        // Match sp_helptext or sp_help before cursor on current line
        var match = textBeforeCursor.match(/(?:(?:exec|execute)\s+)?(sp_helptext|sp_help)\s+(?:@objname\s*=\s*)?N?(['"]?)/i);
        if (!match) {
            var fullTextUntilPosition = model.getValueInRange({
                startLineNumber: 1,
                startColumn: 1,
                endLineNumber: position.lineNumber,
                endColumn: position.column
            });
            match = fullTextUntilPosition.match(/(?:(?:exec|execute)\s+)?(sp_helptext|sp_help)\s+(?:@objname\s*=\s*)?N?(['"]?)$/i);
            if (!match) return null;
        }

        var matchIndex = match.index;
        var fullMatch = match[0];
        var quoteChar = match[2] || "";
        var argStartCol = matchIndex + fullMatch.length + 1;

        if (col < argStartCol) return null;

        if (quoteChar) {
            var textAfterArgStart = lineContent.substring(argStartCol - 1);
            var closingQuoteRelIndex = textAfterArgStart.indexOf(quoteChar);
            var argEndCol;
            var hasClosingQuote = false;

            if (closingQuoteRelIndex >= 0) {
                hasClosingQuote = true;
                argEndCol = argStartCol + closingQuoteRelIndex;
                if (col > argEndCol + 1) {
                    return null;
                }
            } else {
                argEndCol = lineContent.length + 1;
            }

            var typedPrefix = lineContent.substring(argStartCol - 1, col - 1);

            return {
                quoteChar: quoteChar,
                hasClosingQuote: hasClosingQuote,
                typedPrefix: typedPrefix,
                replaceRange: {
                    startLineNumber: position.lineNumber,
                    endLineNumber: position.lineNumber,
                    startColumn: argStartCol,
                    endColumn: hasClosingQuote ? argEndCol : col
                }
            };
        } else {
            var textFromArg = lineContent.substring(argStartCol - 1);
            var spaceMatch = textFromArg.match(/\s/);
            var argEndCol = spaceMatch ? (argStartCol + spaceMatch.index) : (lineContent.length + 1);
            if (col > argEndCol) return null;

            var typedPrefix = lineContent.substring(argStartCol - 1, col - 1);
            return {
                quoteChar: "",
                hasClosingQuote: false,
                typedPrefix: typedPrefix,
                replaceRange: {
                    startLineNumber: position.lineNumber,
                    endLineNumber: position.lineNumber,
                    startColumn: argStartCol,
                    endColumn: argEndCol
                }
            };
        }
    }

    function getActiveStatementContext(model, position) {
        var lineCount = model.getLineCount();
        var curLine = position.lineNumber;
        var curCol = position.column;

        var stmtStarters = /^\s*(?:--.*)?(?:;?\s*WITH|SELECT|INSERT|UPDATE|DELETE|MERGE|EXEC|EXECUTE|CREATE|ALTER|DROP|TRUNCATE|DECLARE|SET|USE)\b/i;
        var setOps = /^\s*(?:UNION(?:\s+ALL)?|EXCEPT|INTERSECT)\b/i;
        var batchSep = /^\s*GO\s*(?:--.*)?$/i;

        function stripCommentsAndStrings(text) {
            return (text || "").replace(/'(?:''|[^'])*'/g, "''").replace(/--.*$/, "");
        }

        function countParens(str) {
            var clean = stripCommentsAndStrings(str);
            var open = 0, close = 0;
            for (var i = 0; i < clean.length; i++) {
                if (clean[i] === '(') open++;
                else if (clean[i] === ')') close++;
            }
            return { open: open, close: close };
        }

        var curLineText = model.getLineContent(curLine) || "";

        // If current line is completely blank and next non-empty line starts a new statement,
        // treat as independent insertion point ONLY when the line above isn't mid-clause (e.g. after WHERE / AND / ON / comma / open '(').
        if (!curLineText.trim()) {
            var prevNonEmptyIdx = -1;
            for (var pIdx = curLine - 1; pIdx >= 1; pIdx--) {
                var pText = stripCommentsAndStrings(model.getLineContent(pIdx)).trim();
                if (pText) { prevNonEmptyIdx = pIdx; break; }
            }
            var prevCleanTrim = prevNonEmptyIdx > 0
                ? stripCommentsAndStrings(model.getLineContent(prevNonEmptyIdx)).trim()
                : "";
            var openClauseEndRegex = /(?:[,(=<>+\-*/]|\b(?:SELECT|DISTINCT|TOP|FROM|JOIN|INNER\s+JOIN|LEFT\s+JOIN|RIGHT\s+JOIN|FULL\s+JOIN|FULL\s+OUTER\s+JOIN|CROSS\s+JOIN|ON|WHERE|AND|OR|NOT|IN|SET|VALUES|HAVING|ORDER\s+BY|GROUP\s+BY|INTO|UPDATE|DELETE|WHEN|THEN|ELSE|CASE|AS|UNION(?:\s+ALL)?))\s*$/i;
            var isPrevOpenClause = prevCleanTrim.length > 0 && !/;\s*$/.test(prevCleanTrim) && openClauseEndRegex.test(prevCleanTrim);

            if (!isPrevOpenClause) {
                var nextNonEmptyIdx = -1;
                for (var n = curLine + 1; n <= lineCount; n++) {
                    var nText = stripCommentsAndStrings(model.getLineContent(n)).trim();
                    if (nText) { nextNonEmptyIdx = n; break; }
                }
                if (nextNonEmptyIdx > 0 && stmtStarters.test(stripCommentsAndStrings(model.getLineContent(nextNonEmptyIdx)))) {
                    return {
                        startLineNumber: curLine,
                        startColumn: 1,
                        endLineNumber: curLine,
                        endColumn: 1,
                        statementText: "",
                        textUntilCursor: ""
                    };
                }
            }
        }

        // 1. Scan upwards to find start
        var startLine = 1;
        var startCol = 1;

        var curLineBeforeCursor = curLineText.substring(0, curCol - 1);
        var cleanBefore = stripCommentsAndStrings(curLineBeforeCursor);
        var lastSemiOnCurLine = cleanBefore.lastIndexOf(';');
        if (lastSemiOnCurLine >= 0) {
            startLine = curLine;
            startCol = lastSemiOnCurLine + 2;
        } else {
            var parenDepth = 0;
            for (var i = curLine; i >= 1; i--) {
                var line = model.getLineContent(i) || "";
                var clean = stripCommentsAndStrings(line);
                var p = countParens(line);
                
                var parenDepthBeforeLine = parenDepth;
                parenDepth += (p.close - p.open);

                if (i < curLine) {
                    if (batchSep.test(clean)) {
                        startLine = i + 1;
                        startCol = 1;
                        break;
                    }

                    var semiIdx = clean.lastIndexOf(';');
                    if (semiIdx >= 0) {
                        var afterSemi = clean.substring(semiIdx + 1).trim();
                        if (afterSemi.length > 0) {
                            startLine = i;
                            startCol = semiIdx + 2;
                        } else {
                            startLine = i + 1;
                            startCol = 1;
                        }
                        break;
                    }

                    var nextLineClean = stripCommentsAndStrings(model.getLineContent(i + 1) || "");
                    if (parenDepthBeforeLine <= 0 && stmtStarters.test(nextLineClean)) {
                        var isSetOpNext = setOps.test(nextLineClean) || setOps.test(clean.trim());
                        if (!isSetOpNext) {
                            startLine = i + 1;
                            startCol = 1;
                            break;
                        }
                    }

                    if (parenDepth <= 0 && stmtStarters.test(clean)) {
                        var prevClean = i > 1 ? stripCommentsAndStrings(model.getLineContent(i - 1)).trim() : "";
                        var isSetOpPrev = setOps.test(clean) || setOps.test(prevClean);
                        if (!isSetOpPrev) {
                            startLine = i;
                            startCol = 1;
                            break;
                        }
                    }
                } else if (i === curLine) {
                    if (parenDepth <= 0 && stmtStarters.test(clean)) {
                        var prevClean = i > 1 ? stripCommentsAndStrings(model.getLineContent(i - 1)).trim() : "";
                        var isSetOpPrev = setOps.test(clean) || setOps.test(prevClean);
                        if (!isSetOpPrev) {
                            startLine = i;
                            startCol = 1;
                            break;
                        }
                    }
                }
            }
        }

        // If statement starts with SELECT/INSERT/UPDATE/DELETE/MERGE right after a CTE closing ')',
        // extend startLine upward to include the enclosing WITH ... AS (...) block.
        while (startLine > 1 && startCol === 1) {
            var starterClean = stripCommentsAndStrings(model.getLineContent(startLine)).trim();
            if (!/^(?:SELECT|INSERT|UPDATE|DELETE|MERGE)\b/i.test(starterClean)) break;

            var aboveIdx = startLine - 1;
            while (aboveIdx >= 1 && !stripCommentsAndStrings(model.getLineContent(aboveIdx)).trim()) {
                aboveIdx--;
            }
            if (aboveIdx < 1) break;
            var aboveClean = stripCommentsAndStrings(model.getLineContent(aboveIdx)).trim();
            if (!/\)\s*$/.test(aboveClean)) break;

            var cDepth = 0;
            var foundWithStart = -1;
            var foundWithCol = 1;
            for (var k = aboveIdx; k >= 1; k--) {
                var kcRaw = model.getLineContent(k);
                var kc = stripCommentsAndStrings(kcRaw);
                if (k < aboveIdx && batchSep.test(kc)) break;

                if (k < aboveIdx) {
                    var kSemi = kc.lastIndexOf(';');
                    if (kSemi >= 0) {
                        var afterSemiCte = kc.substring(kSemi + 1);
                        if (/^\s*WITH\b/i.test(afterSemiCte)) {
                            foundWithStart = k;
                            foundWithCol = kSemi + 2;
                        }
                        break;
                    }
                }

                var kp = countParens(kcRaw);
                cDepth += (kp.close - kp.open);
                if (cDepth <= 0 && /^\s*;?\s*WITH\b/i.test(kc)) {
                    var semiInWith = kc.lastIndexOf(';');
                    foundWithStart = k;
                    foundWithCol = semiInWith >= 0 ? (semiInWith + 2) : 1;
                    break;
                }
                // Stop if balanced parens close back to 0 inside a non-CTE statement (e.g., WHERE x IN (1, 2))
                if (cDepth <= 0 && !/^\s*(?:,?\s*[a-zA-Z0-9_\[\]]+(?:\s*\([^)]*\))?\s+AS\s*\(|\))/i.test(kc)) {
                    break;
                }
            }
            if (foundWithStart > 0) {
                startLine = foundWithStart;
                startCol = foundWithCol;
            } else {
                break;
            }
        }

        // 2. Scan downwards to find end
        var endLine = lineCount;
        var lastLineText = model.getLineContent(lineCount) || "";
        var endCol = lastLineText.length + 1;

        var curLineAfterCursor = curLineText.substring(curCol - 1);
        var cleanAfter = stripCommentsAndStrings(curLineAfterCursor);
        var firstSemiAfter = cleanAfter.indexOf(';');
        if (firstSemiAfter >= 0) {
            endLine = curLine;
            endCol = curCol + firstSemiAfter + 1;
        } else {
            var downParenDepth = 0;
            for (var j = curLine; j <= lineCount; j++) {
                var line = model.getLineContent(j) || "";
                var clean = stripCommentsAndStrings(line);
                var p = countParens(line);
                downParenDepth += (p.open - p.close);

                if (j > curLine) {
                    if (batchSep.test(clean)) {
                        endLine = j - 1;
                        endCol = (model.getLineContent(j - 1) || "").length + 1;
                        break;
                    }

                    var prevLineRaw = model.getLineContent(j - 1) || "";
                    var isBlankSeparatedTopLevelStarter =
                        !prevLineRaw.trim() &&
                        /^(?:SELECT|WITH|INSERT|UPDATE|DELETE|MERGE|CREATE|ALTER|DROP|EXEC|EXECUTE)\b/i.test(clean);
                    if ((downParenDepth <= 0 || isBlankSeparatedTopLevelStarter) && stmtStarters.test(clean)) {
                        var prevLineClean = stripCommentsAndStrings(prevLineRaw).trim();
                        if (!setOps.test(clean) && !setOps.test(prevLineClean)) {
                            var actualEndLine = j - 1;
                            while (actualEndLine > curLine && !stripCommentsAndStrings(model.getLineContent(actualEndLine) || "").trim()) {
                                actualEndLine--;
                            }
                            endLine = actualEndLine;
                            endCol = (model.getLineContent(actualEndLine) || "").length + 1;
                            break;
                        }
                    }

                    var semiIdx = clean.indexOf(';');
                    if (semiIdx >= 0) {
                        endLine = j;
                        endCol = semiIdx + 2;
                        break;
                    }
                }
            }
        }

        if (startLine < 1) startLine = 1;
        if (startCol < 1) startCol = 1;
        if (endLine > lineCount) endLine = lineCount;
        if (endLine < startLine) endLine = startLine;

        var statementText = model.getValueInRange({
            startLineNumber: startLine,
            startColumn: startCol,
            endLineNumber: endLine,
            endColumn: endCol
        });

        var textUntilCursor = model.getValueInRange({
            startLineNumber: startLine,
            startColumn: startCol,
            endLineNumber: curLine,
            endColumn: curCol
        });

        return {
            startLineNumber: startLine,
            startColumn: startCol,
            endLineNumber: endLine,
            endColumn: endCol,
            statementText: statementText,
            textUntilCursor: textUntilCursor
        };
    }

    function analyzeClauseContext(textUntilCursor) {
        var clean = (textUntilCursor || "")
            .replace(/'(?:''|[^'])*'/g, "''")
            .replace(/--.*$/gm, "")
            .replace(/\/\*[\s\S]*?\*\//g, "");

        var parenDepth = 0;
        var lastOpenParenIdx = -1;
        for (var i = 0; i < clean.length; i++) {
            if (clean[i] === '(') {
                parenDepth++;
                lastOpenParenIdx = i;
            } else if (clean[i] === ')') {
                parenDepth--;
                if (parenDepth === 0) lastOpenParenIdx = -1;
            }
        }

        var textToScan = (parenDepth > 0 && lastOpenParenIdx >= 0)
            ? clean.substring(lastOpenParenIdx + 1)
            : clean;

        var clauseRegex = /\b(SELECT|FROM|JOIN|INNER\s+JOIN|LEFT\s+JOIN|RIGHT\s+JOIN|FULL\s+JOIN|FULL\s+OUTER\s+JOIN|CROSS\s+JOIN|ON|WHERE|HAVING|GROUP\s+BY|ORDER\s+BY|SET|VALUES|INTO|UPDATE|DELETE)\b/gi;
        var matches = [];
        var cm;
        while ((cm = clauseRegex.exec(textToScan)) !== null) {
            matches.push({
                kw: cm[1].toUpperCase().replace(/\s+/g, ' '),
                index: cm.index,
                length: cm[0].length
            });
        }

        if (matches.length === 0) {
            if (parenDepth > 0 && lastOpenParenIdx >= 0) {
                var beforeOpenParen = clean.substring(0, lastOpenParenIdx);
                if (/insert(?:\s+into)?\s+(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?[a-zA-Z0-9_]+\]?\s*$/i.test(beforeOpenParen)) {
                    return {
                        clause: 'INSERT_COLUMNS',
                        inParens: true,
                        hasExpression: false
                    };
                }
                if (/\bvalues\s*$/i.test(beforeOpenParen)) {
                    return {
                        clause: 'VALUES',
                        inParens: true,
                        hasExpression: false
                    };
                }
            }
            return {
                clause: 'SELECT',
                inParens: parenDepth > 0,
                hasExpression: false
            };
        }

        var lastMatch = matches[matches.length - 1];
        var clauseName = lastMatch.kw;
        if (clauseName.indexOf('JOIN') >= 0) clauseName = 'JOIN';

        var rawAfterClauseKw = textToScan.substring(lastMatch.index + lastMatch.length);
        var withoutLastToken = rawAfterClauseKw.replace(/[a-zA-Z0-9_\[\]\.]+$/, '').trim();

        // An expression exists if there's text between the clause keyword and the active token,
        // UNLESS that text ends with an operator/connector (AND, OR, NOT, comma, =, <, >, etc.)
        var endsWithOperator = /(?:\b(?:AND|OR|NOT|IN|LIKE|BETWEEN|ON|WHERE|HAVING|SET)\b|[=<>!,]+)\s*$/i.test(withoutLastToken);
        var hasExpression = withoutLastToken.length > 0 && !endsWithOperator;

        return {
            clause: clauseName,
            inParens: parenDepth > 0,
            hasExpression: hasExpression
        };
    }

    function getContextualKeywords(clauseInfo) {
        var clause = clauseInfo.clause;
        var inParens = clauseInfo.inParens;
        var hasExpression = clauseInfo.hasExpression;
        var exprKeywords = ['CASE', 'WHEN', 'THEN', 'ELSE', 'END', 'CAST', 'CONVERT', 'NULL'];

        switch (clause) {
            case 'WHERE':
                var whereKws = [];
                if (hasExpression) {
                    whereKws.push('AND', 'OR', 'ORDER BY', 'GROUP BY', 'HAVING', 'UNION', 'UNION ALL');
                }
                whereKws.push('NOT', 'IN', 'EXISTS', 'BETWEEN', 'LIKE', 'IS NULL', 'IS NOT NULL');
                whereKws.push.apply(whereKws, exprKeywords);
                if (inParens) {
                    whereKws.push('SELECT', 'DISTINCT', 'TOP');
                }
                return whereKws;

            case 'HAVING':
                var havingKws = [];
                if (hasExpression) {
                    havingKws.push('AND', 'OR', 'ORDER BY', 'UNION', 'UNION ALL');
                }
                havingKws.push('NOT', 'IN', 'EXISTS', 'BETWEEN', 'LIKE', 'IS NULL', 'IS NOT NULL');
                havingKws.push.apply(havingKws, exprKeywords);
                return havingKws;

            case 'INSERT_COLUMNS':
                return [];

            case 'INTO':
                return inParens ? [] : ['VALUES', 'SELECT', 'OUTPUT'];

            case 'VALUES':
                return ['NULL', 'DEFAULT', 'CAST', 'CONVERT', 'CASE', 'WHEN', 'THEN', 'ELSE', 'END'];

            case 'ON':
                var onKws = [];
                if (hasExpression) {
                    onKws.push(
                        'WHERE', 'AND', 'OR',
                        'INNER JOIN', 'LEFT JOIN', 'RIGHT JOIN', 'FULL OUTER JOIN', 'CROSS JOIN',
                        'GROUP BY', 'ORDER BY', 'UNION', 'UNION ALL'
                    );
                }
                onKws.push('NOT', 'IN', 'BETWEEN', 'LIKE', 'IS NULL', 'IS NOT NULL');
                onKws.push.apply(onKws, exprKeywords);
                return onKws;

            case 'ORDER BY':
                return ['ASC', 'DESC'];

            case 'GROUP BY':
                return ['HAVING', 'ORDER BY', 'UNION', 'UNION ALL'];

            case 'SELECT':
                var selectKws = ['DISTINCT', 'TOP', 'AS', 'FROM'];
                selectKws.push.apply(selectKws, exprKeywords);
                if (inParens) {
                    selectKws.push('SELECT');
                }
                return selectKws;

            case 'SET':
                var setKws = ['WHERE', 'FROM', 'NULL'];
                setKws.push.apply(setKws, exprKeywords);
                return setKws;

            case 'UPDATE':
                return ['SET', 'WHERE'];

            case 'DELETE':
                return ['WHERE', 'FROM', 'TOP'];

            case 'FROM':
                if (clauseInfo.isCompletedSingleTableDelete) {
                    return ['WHERE'];
                }
            case 'JOIN':
                return [
                    'AS', 'ON', 'WHERE', 'INNER JOIN', 'LEFT JOIN', 'RIGHT JOIN',
                    'FULL OUTER JOIN', 'CROSS JOIN', 'ORDER BY', 'GROUP BY'
                ];

            default:
                return [
                    'SELECT', 'FROM', 'WHERE', 'INNER JOIN', 'LEFT JOIN', 'RIGHT JOIN',
                    'FULL OUTER JOIN', 'CROSS JOIN', 'ON', 'GROUP BY', 'ORDER BY',
                    'HAVING', 'AND', 'OR', 'NOT', 'IN', 'EXISTS', 'BETWEEN', 'LIKE',
                    'IS NULL', 'IS NOT NULL', 'AS', 'DESC', 'ASC', 'UNION', 'UNION ALL',
                    'TOP', 'DISTINCT', 'INSERT INTO', 'VALUES', 'UPDATE', 'SET', 'DELETE',
                    'EXEC', 'DECLARE', 'CAST', 'CONVERT', 'CASE', 'WHEN', 'THEN', 'ELSE', 'END'
                ];
        }
    }

    var sqlScopeKeywords = new Set([
        'select', 'distinct', 'top', 'from', 'where', 'and', 'or', 'not', 'in', 'is', 'null',
        'like', 'between', 'exists', 'case', 'when', 'then', 'else', 'end', 'as', 'join',
        'inner', 'left', 'right', 'full', 'outer', 'cross', 'on', 'group', 'order', 'by',
        'having', 'asc', 'desc', 'union', 'all', 'set', 'values', 'into', 'update', 'delete',
        'cast', 'convert', 'over', 'partition'
    ]);

    function stripCommentsAndStringsSql(text) {
        return (text || "")
            .replace(/'(?:''|[^'])*'/g, "''")
            .replace(/--.*$/gm, " ")
            .replace(/\/\*[\s\S]*?\*\//g, " ");
    }

    function normalizeTableName(tbl) {
        if (!tbl) return "";
        return tbl.toLowerCase().replace(/[\[\]]/g, "").trim();
    }

    function tablesMatch(t1, t2) {
        var n1 = normalizeTableName(t1);
        var n2 = normalizeTableName(t2);
        if (!n1 || !n2) return false;
        if (n1 === n2) return true;
        var parts1 = n1.split('.');
        var parts2 = n2.split('.');
        var name1 = parts1[parts1.length - 1];
        var name2 = parts2[parts2.length - 1];
        if (name1 === name2) {
            if (parts1.length === 1 || parts2.length === 1) return true;
            if (parts1[0] === parts2[0]) return true;
        }
        return false;
    }

    function maskInnerParens(text, startIdx, endIdx) {
        var out = "";
        var depth = 0;
        var limit = Math.min(text.length, endIdx);
        for (var i = Math.max(0, startIdx); i < limit; i++) {
            var ch = text[i];
            if (ch === '(') {
                if (depth === 0) out += '(';
                depth++;
            } else if (ch === ')') {
                if (depth > 0) depth--;
                if (depth === 0) out += ')';
            } else if (depth === 0) {
                out += ch;
            }
        }
        return out;
    }

    function splitTopLevelCommaItems(text) {
        var items = [];
        var current = "";
        var depth = 0;
        for (var i = 0; i < text.length; i++) {
            var ch = text[i];
            if (ch === '(') depth++;
            else if (ch === ')' && depth > 0) depth--;
            if (ch === ',' && depth === 0) {
                if (current.trim()) items.push(current.trim());
                current = "";
            } else {
                current += ch;
            }
        }
        if (current.trim()) items.push(current.trim());
        return items;
    }

    function findMatchingParenIndex(text, openIdx) {
        var depth = 0;
        for (var i = openIdx; i < text.length; i++) {
            if (text[i] === '(') depth++;
            else if (text[i] === ')') {
                depth--;
                if (depth === 0) return i;
            }
        }
        return -1;
    }

    function isTableOrViewSynonym(syn) {
        return !!syn && (syn.targetKind === 'Table' || syn.targetKind === 'View');
    }

    function resolveTableOrView(rawName, cteMap) {
        if (!rawName) return null;
        if (cteMap) {
            var cleanKey = normalizeTableName(rawName);
            if (cteMap[cleanKey]) return cteMap[cleanKey];
        }
        if (window.sqlTables) {
            var tbl = window.sqlTables.find(function(t) { return tablesMatch(t.fullName, rawName); });
            if (tbl) return tbl;
        }
        if (window.sqlViews) {
            var vw = window.sqlViews.find(function(v) { return tablesMatch(v.fullName, rawName); });
            if (vw) return vw;
        }
        if (window.sqlSynonyms) {
            var syn = window.sqlSynonyms.find(function(s) {
                return isTableOrViewSynonym(s) && tablesMatch(s.fullName, rawName);
            });
            if (syn) return syn;
        }
        return null;
    }

    function extractDerivedTables(rawScopeSpan, nonAliasKw, cteMap) {
        var derivedMap = {};
        if (!rawScopeSpan || rawScopeSpan.indexOf('(') === -1) return derivedMap;

        var regex = /\b(?:from|join|apply)\s*\(/gi;
        var m;
        while ((m = regex.exec(rawScopeSpan)) !== null) {
            var openIdx = rawScopeSpan.indexOf('(', m.index);
            if (openIdx < 0) continue;

            var depthBefore = 0;
            for (var d = 0; d < m.index; d++) {
                if (rawScopeSpan[d] === '(') depthBefore++;
                else if (rawScopeSpan[d] === ')' && depthBefore > 0) depthBefore--;
            }
            if (depthBefore !== 0) continue;

            var closeIdx = findMatchingParenIndex(rawScopeSpan, openIdx);
            if (closeIdx < 0) continue;

            var innerSql = rawScopeSpan.substring(openIdx + 1, closeIdx);
            var innerMasked = maskInnerParens(innerSql, 0, innerSql.length);
            if (!/^\s*SELECT\b/i.test(innerMasked)) continue;

            var afterClose = rawScopeSpan.substring(closeIdx + 1);
            var aliasMatch = afterClose.match(/^\s*(?:as\s+)?\[?([a-zA-Z_][a-zA-Z0-9_]*)\]?/i);
            if (!aliasMatch) continue;
            var alias = aliasMatch[1];
            if (!alias || nonAliasKw.has(alias.toLowerCase())) continue;

            var cols = extractCteColumns(innerSql, null, nonAliasKw, cteMap);
            derivedMap[alias.toLowerCase()] = {
                name: alias,
                schema: '',
                fullName: alias,
                columns: cols,
                primaryKeys: [],
                relations: [],
                isDerived: true
            };
        }
        return derivedMap;
    }

    function extractTableRefsFromScope(scopeMasked, nonAliasKw, cteMap, derivedMap) {
        var refs = [];
        var aliasMap = {};
        var seenKeys = new Set();

        var fromMatch = scopeMasked.match(/\bfrom\b/i);
        if (fromMatch && fromMatch.index >= 0) {
            var afterFrom = scopeMasked.substring(fromMatch.index);
            var endClauseMatch = afterFrom.match(/\b(?:where|group\s+by|order\s+by|having|set|values|output|union|except|intersect|option|for)\b/i);
            var fromClauseOnly = endClauseMatch ? afterFrom.substring(0, endClauseMatch.index) : afterFrom;

            var tableClauseRegex = /(?:from|join|apply|,)\s+(?:(\(\s*\))|([a-zA-Z0-9_\[\]\.]+))(?:\s+(?:as\s+)?([a-zA-Z0-9_\[\]]+))?/gi;
            var tMatch;
            while ((tMatch = tableClauseRegex.exec(fromClauseOnly)) !== null) {
                var isDerivedSource = !!tMatch[1];
                var rawTableName = (tMatch[2] || "").trim();
                var rawAlias = (tMatch[3] || "").trim();
                var cleanAlias = rawAlias.replace(/[\[\]]/g, '');
                var isRealAlias = cleanAlias && !nonAliasKw.has(cleanAlias.toLowerCase());
                var alias = isRealAlias ? cleanAlias : "";

                var matchedObj = null;
                if (isDerivedSource) {
                    if (alias && derivedMap && derivedMap[alias.toLowerCase()]) {
                        matchedObj = derivedMap[alias.toLowerCase()];
                    }
                } else {
                    matchedObj = resolveTableOrView(rawTableName, cteMap);
                }

                if (matchedObj) {
                    if (alias) {
                        aliasMap[alias] = matchedObj.fullName;
                    }
                    var refKey = (matchedObj.fullName || rawTableName || alias).toLowerCase() + '::' + alias.toLowerCase();
                    if (!seenKeys.has(refKey)) {
                        seenKeys.add(refKey);
                        refs.push({
                            tableObj: matchedObj,
                            alias: alias,
                            qualifier: alias || matchedObj.name || matchedObj.fullName
                        });
                    }
                } else if (alias && rawTableName) {
                    aliasMap[alias] = rawTableName;
                }
            }
        } else {
            var dmlTableRegex = /(?:update|delete(?:\s+top\s*\(\s*[^)]*\s*\))?|insert(?:\s+into)?)\s+([a-zA-Z0-9_\[\]\.]+)/gi;
            var dMatch;
            while ((dMatch = dmlTableRegex.exec(scopeMasked)) !== null) {
                var dmlTableName = (dMatch[1] || "").trim();
                var matchedDml = resolveTableOrView(dmlTableName, cteMap);
                if (matchedDml) {
                    var dmlKey = (matchedDml.fullName || dmlTableName).toLowerCase() + '::';
                    if (!seenKeys.has(dmlKey)) {
                        seenKeys.add(dmlKey);
                        refs.push({
                            tableObj: matchedDml,
                            alias: "",
                            qualifier: matchedDml.name || matchedDml.fullName
                        });
                    }
                }
            }
        }

        return { refs: refs, aliasMap: aliasMap };
    }

    function extractCteColumns(cteBody, explicitCols, nonAliasKw, cteMap) {
        if (explicitCols && explicitCols.length > 0) return explicitCols;

        var masked = maskInnerParens(cteBody, 0, cteBody.length);
        var selectMatch = masked.match(/^\s*SELECT\b(?:\s+(?:ALL|DISTINCT))?(?:\s+TOP\s*\(\s*\)\s*(?:PERCENT\s*)?(?:WITH\s+TIES\s*)?|\s+TOP\s+\d+\s*(?:PERCENT\s*)?(?:WITH\s+TIES\s*)?)?/i);
        if (!selectMatch) return [];

        var bodyAfterSelect = masked.substring(selectMatch[0].length);
        var fromInCte = bodyAfterSelect.search(/\bfrom\b/i);
        var selectListText = fromInCte >= 0 ? bodyAfterSelect.substring(0, fromInCte) : bodyAfterSelect;

        var cteRefs = null;
        var cols = [];
        var seenCols = new Set();
        var items = splitTopLevelCommaItems(selectListText);

        items.forEach(function(item) {
            var trimmed = item.trim();
            if (!trimmed) return;

            if (trimmed === '*' || /^[a-zA-Z0-9_\[\]]+\.\*$/.test(trimmed)) {
                if (!cteRefs) cteRefs = extractTableRefsFromScope(masked, nonAliasKw, cteMap, extractDerivedTables(cteBody, nonAliasKw, cteMap)).refs;
                var wildQualifier = trimmed.indexOf('.') > 0 ? trimmed.split('.')[0].replace(/[\[\]]/g, '').toLowerCase() : null;
                cteRefs.forEach(function(r) {
                    if (wildQualifier && (r.alias || '').toLowerCase() !== wildQualifier && (r.tableObj.name || '').toLowerCase() !== wildQualifier) {
                        return;
                    }
                    (r.tableObj.columns || []).forEach(function(c) {
                        if (!seenCols.has(c.toLowerCase())) {
                            seenCols.add(c.toLowerCase());
                            cols.push(c);
                        }
                    });
                });
                return;
            }

            var colName = null;
            var asMatch = trimmed.match(/\bAS\s+\[?([a-zA-Z0-9_]+)\]?\s*$/i);
            if (asMatch) {
                colName = asMatch[1];
            } else if (/^(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?([a-zA-Z0-9_]+)\]?$/.test(trimmed)) {
                colName = trimmed.match(/\[?([a-zA-Z0-9_]+)\]?$/)[1];
            } else {
                var trailingAlias = trimmed.match(/[\s\)]\[?([a-zA-Z0-9_]+)\]?\s*$/);
                if (trailingAlias && !sqlScopeKeywords.has(trailingAlias[1].toLowerCase())) {
                    colName = trailingAlias[1];
                }
            }

            if (colName && !seenCols.has(colName.toLowerCase())) {
                seenCols.add(colName.toLowerCase());
                cols.push(colName);
            }
        });

        return cols;
    }

    function parseCtesFromStatement(cleanStatement, nonAliasKw) {
        var cteMap = {};
        var cteList = [];
        var withMatch = cleanStatement.match(/^\s*;?\s*WITH\b/i);
        if (!withMatch) {
            return { cteMap: cteMap, cteList: cteList, afterCtesOffset: 0 };
        }

        var pos = withMatch[0].length;
        var afterCtesOffset = 0;

        while (pos < cleanStatement.length) {
            var rest = cleanStatement.substring(pos);
            var cteHeaderMatch = rest.match(/^\s*\[?([a-zA-Z_][a-zA-Z0-9_]*)\]?\s*(?:\(([^)]*)\)\s*)?AS\s*\(/i);
            if (!cteHeaderMatch) break;

            var cteName = cteHeaderMatch[1];
            var explicitCols = null;
            if (cteHeaderMatch[2]) {
                explicitCols = cteHeaderMatch[2]
                    .split(',')
                    .map(function(c) { return c.replace(/[\[\]]/g, '').trim(); })
                    .filter(Boolean);
            }

            var openParenIdx = pos + cteHeaderMatch[0].length - 1;
            var closeParenIdx = findMatchingParenIndex(cleanStatement, openParenIdx);
            if (closeParenIdx < 0) break;

            var cteBody = cleanStatement.substring(openParenIdx + 1, closeParenIdx);
            var cteCols = extractCteColumns(cteBody, explicitCols, nonAliasKw, cteMap);
            var cteObj = {
                name: cteName,
                schema: '',
                fullName: cteName,
                columns: cteCols,
                primaryKeys: [],
                relations: [],
                isCte: true,
                bodyStart: openParenIdx + 1,
                bodyEnd: closeParenIdx
            };
            cteMap[cteName.toLowerCase()] = cteObj;
            cteList.push(cteObj);

            pos = closeParenIdx + 1;
            afterCtesOffset = pos;

            var commaCheck = cleanStatement.substring(pos).match(/^\s*,/);
            if (commaCheck) {
                pos += commaCheck[0].length;
            } else {
                break;
            }
        }

        return { cteMap: cteMap, cteList: cteList, afterCtesOffset: afterCtesOffset };
    }

    function extractReferencedColumns(scopeMasked) {
        var qualified = new Set();
        var names = new Set();
        var selectQualified = new Set();
        var selectNames = new Set();

        var fromMatch = scopeMasked.match(/\bfrom\b/i);
        var selectEnd = fromMatch ? fromMatch.index : -1;
        var selectPart = selectEnd > 0 ? scopeMasked.substring(0, selectEnd) : "";

        // Exclude FROM...JOIN... table & alias declarations from referenced column tokens
        var scanPart = scopeMasked;
        if (fromMatch && fromMatch.index >= 0) {
            var afterFrom = scopeMasked.substring(fromMatch.index);
            var nextClause = afterFrom.match(/\b(?:where|group\s+by|order\s+by|having|set|values|output|on)\b/i);
            var beforeFrom = scopeMasked.substring(0, fromMatch.index);
            var afterTableList = nextClause ? afterFrom.substring(nextClause.index) : "";
            scanPart = beforeFrom + " " + afterTableList;
        }

        function collectFromSlice(slice, qSet, nSet) {
            var identRegex = /(?:\[?([a-zA-Z_][a-zA-Z0-9_]*)\]?\.)?\[?([a-zA-Z_][a-zA-Z0-9_]*)\]?/g;
            var m;
            while ((m = identRegex.exec(slice)) !== null) {
                var colLower = m[2].toLowerCase();
                if (sqlScopeKeywords.has(colLower)) continue;
                if (m[1]) {
                    qSet.add(m[1].toLowerCase() + '.' + colLower);
                } else {
                    nSet.add(colLower);
                }
            }
        }

        if (selectPart) collectFromSlice(selectPart, selectQualified, selectNames);
        collectFromSlice(scanPart, qualified, names);

        return {
            qualified: qualified,
            names: names,
            selectQualified: selectQualified,
            selectNames: selectNames
        };
    }

    function buildKeyColumnSet(tableObj) {
        var keySet = new Set();
        if (!tableObj) return keySet;
        if (Array.isArray(tableObj.primaryKeys)) {
            tableObj.primaryKeys.forEach(function(pk) {
                if (pk) keySet.add(pk.toLowerCase());
            });
        }
        if (Array.isArray(tableObj.relations)) {
            tableObj.relations.forEach(function(r) {
                if (r && r.fromCol) keySet.add(r.fromCol.toLowerCase());
            });
        }
        [window.sqlTables, window.sqlViews].forEach(function(collection) {
            if (!collection) return;
            collection.forEach(function(other) {
                if (Array.isArray(other.relations)) {
                    other.relations.forEach(function(r) {
                        if (r && r.toCol && (tablesMatch(tableObj.fullName, r.toTable) || tablesMatch(tableObj.name, r.toTable) || (tableObj.targetFullName && tablesMatch(tableObj.targetFullName, r.toTable)))) {
                            keySet.add(r.toCol.toLowerCase());
                        }
                    });
                }
            });
        });
        return keySet;
    }

    function buildFkRelatedTableSet(refs) {
        var relatedSet = new Set();
        if (!refs || refs.length === 0) return relatedSet;

        refs.forEach(function(r) {
            var tbl = r.tableObj;
            if (!tbl) return;
            if (Array.isArray(tbl.relations)) {
                tbl.relations.forEach(function(rel) {
                    if (rel && rel.toTable) relatedSet.add(normalizeTableName(rel.toTable));
                });
            }
            [window.sqlTables, window.sqlViews].forEach(function(collection) {
                if (!collection) return;
                collection.forEach(function(other) {
                    if (Array.isArray(other.relations)) {
                        other.relations.forEach(function(rel) {
                            if (rel && (tablesMatch(tbl.fullName, rel.toTable) || tablesMatch(tbl.name, rel.toTable))) {
                                relatedSet.add(normalizeTableName(other.fullName));
                                if (other.name) relatedSet.add(normalizeTableName(other.name));
                            }
                        });
                    }
                });
            });
        });
        return relatedSet;
    }

    var sqlNonAliasKw = new Set([
        'where', 'on', 'join', 'inner', 'left', 'right', 'full', 'outer', 'cross',
        'group', 'order', 'having', 'select', 'as', 'apply', 'from', 'set',
        'union', 'with', 'limit', 'offset', 'top', 'into', 'values', 'table', 'and', 'or', 'not'
    ]);

    function resolveStatementScope(statementText, textUntilCursor, nonAliasKw) {
        var kwSet = nonAliasKw || sqlNonAliasKw;
        var untilRaw = textUntilCursor || "";
        var afterRaw = (statementText || "").substring(untilRaw.length);
        var cleanUntilCursor = stripCommentsAndStringsSql(untilRaw);
        var cleanAfterCursor = stripCommentsAndStringsSql(afterRaw);
        var cleanFullStmt = cleanUntilCursor + cleanAfterCursor;
        var cursorOffset = cleanUntilCursor.length;

        var cteInfo = parseCtesFromStatement(cleanFullStmt, kwSet);

        var parenStack = [];
        for (var i = 0; i < cursorOffset; i++) {
            if (cleanFullStmt[i] === '(') parenStack.push(i);
            else if (cleanFullStmt[i] === ')' && parenStack.length > 0) parenStack.pop();
        }

        var topScopeStart = (cteInfo.afterCtesOffset > 0 && cursorOffset >= cteInfo.afterCtesOffset)
            ? cteInfo.afterCtesOffset
            : 0;

        function buildVisibleCteMap(offset) {
            var visible = {};
            cteInfo.cteList.forEach(function(cte) {
                if (cte.bodyEnd <= offset || offset >= cteInfo.afterCtesOffset) {
                    visible[cte.name.toLowerCase()] = cte;
                }
            });
            return visible;
        }

        var activeScopeStart = topScopeStart;
        var activeScopeEnd = cleanFullStmt.length;
        var outerScopes = [];
        var foundInnerQueryScope = false;

        for (var p = parenStack.length - 1; p >= 0; p--) {
            var openIdx = parenStack[p];
            var closeIdx = findMatchingParenIndex(cleanFullStmt, openIdx);
            var spanEnd = closeIdx > openIdx ? closeIdx : cleanFullStmt.length;
            var spanMasked = maskInnerParens(cleanFullStmt, openIdx + 1, spanEnd);
            if (/^\s*(?:SELECT|WITH|UPDATE|DELETE|INSERT|MERGE)\b/i.test(spanMasked)) {
                if (!foundInnerQueryScope) {
                    activeScopeStart = openIdx + 1;
                    activeScopeEnd = spanEnd;
                    foundInnerQueryScope = true;
                } else {
                    outerScopes.push({
                        start: openIdx + 1,
                        end: spanEnd,
                        cteMap: buildVisibleCteMap(openIdx + 1)
                    });
                }
            }
        }

        if (foundInnerQueryScope && cursorOffset >= cteInfo.afterCtesOffset && topScopeStart < activeScopeStart) {
            outerScopes.push({
                start: topScopeStart,
                end: cleanFullStmt.length,
                cteMap: cteInfo.cteMap
            });
        }

        var activeCteMap = buildVisibleCteMap(activeScopeStart);
        var rawScopeSpan = cleanFullStmt.substring(activeScopeStart, activeScopeEnd);
        var derivedMap = extractDerivedTables(rawScopeSpan, kwSet, activeCteMap);
        var scopeMasked = maskInnerParens(cleanFullStmt, activeScopeStart, activeScopeEnd);
        var scopeUntilCursorMasked = maskInnerParens(cleanFullStmt, activeScopeStart, cursorOffset);
        var primaryParsed = extractTableRefsFromScope(scopeMasked, kwSet, activeCteMap, derivedMap);
        var referencedCols = extractReferencedColumns(scopeMasked);

        var outerAliasMap = {};
        var outerDerivedMap = {};
        outerScopes.forEach(function(os) {
            var oRawSpan = cleanFullStmt.substring(os.start, os.end);
            var oDerived = extractDerivedTables(oRawSpan, kwSet, os.cteMap);
            Object.keys(oDerived).forEach(function(dk) {
                if (!outerDerivedMap[dk]) outerDerivedMap[dk] = oDerived[dk];
            });
            var oMasked = maskInnerParens(cleanFullStmt, os.start, os.end);
            var oParsed = extractTableRefsFromScope(oMasked, kwSet, os.cteMap, oDerived);
            Object.keys(oParsed.aliasMap).forEach(function(k) {
                if (!outerAliasMap[k]) outerAliasMap[k] = oParsed.aliasMap[k];
            });
        });

        return {
            cleanFullStmt: cleanFullStmt,
            cleanUntilCursor: cleanUntilCursor,
            cursorOffset: cursorOffset,
            cteMap: activeCteMap,
            cteList: cteInfo.cteList,
            derivedMap: derivedMap,
            outerDerivedMap: outerDerivedMap,
            afterCtesOffset: cteInfo.afterCtesOffset,
            scopeStart: activeScopeStart,
            scopeEnd: activeScopeEnd,
            scopeMasked: scopeMasked,
            scopeUntilCursorMasked: scopeUntilCursorMasked,
            activeTableRefs: primaryParsed.refs,
            aliasMap: primaryParsed.aliasMap,
            outerAliasMap: outerAliasMap,
            referencedCols: referencedCols
        };
    }

    function isColumnReferenced(qSet, nSet, qual, alias, colLower) {
        if (qual && qSet && qSet.has(qual.toLowerCase() + '.' + colLower)) return true;
        if (alias && qSet && qSet.has(alias.toLowerCase() + '.' + colLower)) return true;
        if (nSet && nSet.has(colLower)) return true;
        return false;
    }

    function computeColumnSortText(opts) {
        var colLower = (opts.colName || "").toLowerCase();
        var refPad = String(opts.refPriorityIdx || 0).padStart(2, '0');
        var colPad = String(opts.colIdx || 0).padStart(4, '0');
        var tail = refPad + '_' + colPad + '_' + opts.colName;
        var refs = opts.referencedCols;

        var isSelectRef = refs && isColumnReferenced(refs.selectQualified, refs.selectNames, opts.qual, opts.alias, colLower);
        var isScopeRef = refs && isColumnReferenced(refs.qualified, refs.names, opts.qual, opts.alias, colLower);

        if (opts.isOnContext) {
            return (opts.isKeyCol ? '0001_0_' : '0002_') + tail;
        }
        if (opts.clause === 'GROUP BY' || opts.clause === 'ORDER BY') {
            if (isSelectRef) return '0001_0_' + tail;
            if (isScopeRef || opts.isKeyCol) return '0001_1_' + tail;
            return '0002_' + tail;
        }
        if (opts.clause === 'WHERE' || opts.clause === 'HAVING' || opts.clause === 'SET') {
            if (isScopeRef) return '0001_0_' + tail;
            if (opts.isKeyCol) return '0001_1_' + tail;
            return '0002_' + tail;
        }
        if (opts.isKeyCol) return '0001_0_' + tail;
        return '0002_' + tail;
    }

    var postTableClauseKeywords = [
        'where', 'on', 'join', 'inner', 'left', 'right', 'full', 'outer', 'cross',
        'group', 'order', 'having', 'union', 'except', 'intersect', 'option', 'for', 'set'
    ];

    function isTypingTableAlias(textBeforeCursor, isCompletedSingleTableDelete) {
        if (isCompletedSingleTableDelete) return false;
        var m = (textBeforeCursor || "").match(/(?:from|join)\s+(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?[a-zA-Z0-9_]+\]?\s+(?:(as)\s+)?([a-zA-Z0-9_]*)$/i);
        if (!m) return false;
        if (m[1]) return true;
        var typedToken = (m[2] || "").toLowerCase();
        if (!typedToken) return true;
        if (typedToken === 'on' || typedToken === 'as') return false;
        if (typedToken.length >= 3 && postTableClauseKeywords.some(function(kw) { return kw.indexOf(typedToken) === 0; })) {
            return false;
        }
        return true;
    }

    var sqlBuiltinFunctions = [
        { name: 'COUNT', snippet: 'COUNT($0)', detail: 'Built-in Function' },
        { name: 'SUM', snippet: 'SUM($0)', detail: 'Built-in Function' },
        { name: 'AVG', snippet: 'AVG($0)', detail: 'Built-in Function' },
        { name: 'MIN', snippet: 'MIN($0)', detail: 'Built-in Function' },
        { name: 'MAX', snippet: 'MAX($0)', detail: 'Built-in Function' },
        { name: 'COUNT_BIG', snippet: 'COUNT_BIG($0)', detail: 'Built-in Function' },
        { name: 'ROW_NUMBER', snippet: 'ROW_NUMBER() OVER ($0)', detail: 'Built-in Function' },
        { name: 'RANK', snippet: 'RANK() OVER ($0)', detail: 'Built-in Function' },
        { name: 'DENSE_RANK', snippet: 'DENSE_RANK() OVER ($0)', detail: 'Built-in Function' },
        { name: 'ISNULL', snippet: 'ISNULL($1, $0)', detail: 'Built-in Function' },
        { name: 'COALESCE', snippet: 'COALESCE($0)', detail: 'Built-in Function' },
        { name: 'NULLIF', snippet: 'NULLIF($1, $0)', detail: 'Built-in Function' },
        { name: 'IIF', snippet: 'IIF($1, $2, $0)', detail: 'Built-in Function' },
        { name: 'TRY_CAST', snippet: 'TRY_CAST($1 AS $0)', detail: 'Built-in Function' },
        { name: 'TRY_CONVERT', snippet: 'TRY_CONVERT($1, $0)', detail: 'Built-in Function' },
        { name: 'GETDATE', snippet: 'GETDATE()', detail: 'Built-in Function' },
        { name: 'GETUTCDATE', snippet: 'GETUTCDATE()', detail: 'Built-in Function' },
        { name: 'SYSDATETIME', snippet: 'SYSDATETIME()', detail: 'Built-in Function' },
        { name: 'DATEADD', snippet: 'DATEADD($1, $2, $0)', detail: 'Built-in Function' },
        { name: 'DATEDIFF', snippet: 'DATEDIFF($1, $2, $0)', detail: 'Built-in Function' },
        { name: 'DATETRUNC', snippet: 'DATETRUNC($1, $0)', detail: 'Built-in Function' },
        { name: 'YEAR', snippet: 'YEAR($0)', detail: 'Built-in Function' },
        { name: 'MONTH', snippet: 'MONTH($0)', detail: 'Built-in Function' },
        { name: 'DAY', snippet: 'DAY($0)', detail: 'Built-in Function' },
        { name: 'EOMONTH', snippet: 'EOMONTH($0)', detail: 'Built-in Function' },
        { name: 'LEN', snippet: 'LEN($0)', detail: 'Built-in Function' },
        { name: 'TRIM', snippet: 'TRIM($0)', detail: 'Built-in Function' },
        { name: 'LTRIM', snippet: 'LTRIM($0)', detail: 'Built-in Function' },
        { name: 'RTRIM', snippet: 'RTRIM($0)', detail: 'Built-in Function' },
        { name: 'LOWER', snippet: 'LOWER($0)', detail: 'Built-in Function' },
        { name: 'UPPER', snippet: 'UPPER($0)', detail: 'Built-in Function' },
        { name: 'SUBSTRING', snippet: 'SUBSTRING($1, $2, $0)', detail: 'Built-in Function' },
        { name: 'REPLACE', snippet: 'REPLACE($1, $2, $0)', detail: 'Built-in Function' },
        { name: 'CHARINDEX', snippet: 'CHARINDEX($1, $0)', detail: 'Built-in Function' },
        { name: 'CONCAT', snippet: 'CONCAT($0)', detail: 'Built-in Function' },
        { name: 'STRING_AGG', snippet: 'STRING_AGG($1, $0)', detail: 'Built-in Function' },
        { name: 'FORMAT', snippet: 'FORMAT($1, $0)', detail: 'Built-in Function' },
        { name: 'ROUND', snippet: 'ROUND($1, $0)', detail: 'Built-in Function' },
        { name: 'ABS', snippet: 'ABS($0)', detail: 'Built-in Function' },
        { name: 'CEILING', snippet: 'CEILING($0)', detail: 'Built-in Function' },
        { name: 'FLOOR', snippet: 'FLOOR($0)', detail: 'Built-in Function' },
        { name: 'NEWID', snippet: 'NEWID()', detail: 'Built-in Function' },
        { name: 'SCOPE_IDENTITY', snippet: 'SCOPE_IDENTITY()', detail: 'Built-in Function' }
    ];

    function findActiveExecProcedure(scanText) {
        if (!scanText) return null;
        var execRegex = /\b(?:exec|execute)\s+(?:@?[a-zA-Z0-9_]+\s*=\s*)?((?:\[?[a-zA-Z_][a-zA-Z0-9_]*\]?\.)*\[?[a-zA-Z_][a-zA-Z0-9_]*\]?)\s+([^;]*)$/i;
        var m = scanText.match(execRegex);
        if (!m) return null;
        var rawProc = m[1];
        var afterProc = m[2] || "";
        var matchedSp = null;
        if (window.sqlSps) {
            matchedSp = window.sqlSps.find(function(sp) {
                return tablesMatch(sp.fullName, rawProc) || tablesMatch(sp.name, rawProc);
            });
        }
        if (!matchedSp && window.sqlSynonyms) {
            matchedSp = window.sqlSynonyms.find(function(s) {
                return s.targetKind === 'Procedure' && (tablesMatch(s.fullName, rawProc) || tablesMatch(s.name, rawProc));
            });
        }
        return {
            rawProc: rawProc,
            matchedSp: matchedSp,
            afterProc: afterProc
        };
    }

    var openAboveClauseEndRegex = /(?:[,(=<>+\-*/%.\[]|::|\|\||\b(?:SELECT|DISTINCT|TOP|FROM|JOIN|INNER|LEFT|RIGHT|FULL|OUTER|CROSS|APPLY|ON|WHERE|AND|OR|NOT|IN|LIKE|BETWEEN|IS|EXISTS|ANY|ALL|SOME|SET|VALUES|HAVING|BY|ORDER|GROUP|INTO|INSERT|UPDATE|DELETE|MERGE|USING|WHEN|THEN|ELSE|CASE|AS|UNION|EXCEPT|INTERSECT|EXEC|EXECUTE|WITH|OVER|PARTITION|OUTPUT|CAST|CONVERT))\s*$/i;
    var sqlStarterKeywordsList = [
        'SELECT', 'INSERT INTO', 'UPDATE', 'DELETE', 'WITH',
        'EXEC', 'DECLARE', 'CREATE', 'ALTER', 'DROP', 'MERGE', 'BEGIN TRANSACTION', 'USE'
    ];

    function isClauseSqlSnippet(code) {
        return /^\s*(?:WHERE|AND|OR|ON|HAVING|GROUP\s+BY|ORDER\s+BY|(?:(?:INNER|LEFT|RIGHT|FULL(?:\s+OUTER)?|CROSS)\s+)?JOIN|UNION(?:\s+ALL)?|EXCEPT|INTERSECT|SET)\b/i.test(code || "");
    }

    function inspectSqlBlockAbove(rawAbove) {
        var len = (rawAbove || "").length;
        var inSingleQuote = false;
        var inBlockComment = false;
        var inLineComment = false;
        var inBracket = false;
        var inDoubleQuote = false;
        var parenDepth = 0;
        var cleanChars = [];

        for (var i = 0; i < len; i++) {
            var ch = rawAbove[i];
            var next = i + 1 < len ? rawAbove[i + 1] : '';

            if (inLineComment) {
                if (ch === '\n' || ch === '\r') {
                    inLineComment = false;
                    cleanChars.push(ch);
                }
                continue;
            }
            if (inBlockComment) {
                if (ch === '*' && next === '/') {
                    inBlockComment = false;
                    cleanChars.push(' ');
                    i++;
                } else if (ch === '\n' || ch === '\r') {
                    cleanChars.push(ch);
                }
                continue;
            }
            if (inSingleQuote) {
                if (ch === "'") {
                    if (next === "'") {
                        i++;
                    } else {
                        inSingleQuote = false;
                        cleanChars.push("'");
                    }
                }
                continue;
            }
            if (inBracket) {
                cleanChars.push(ch);
                if (ch === ']') {
                    if (next === ']') {
                        cleanChars.push(next);
                        i++;
                    } else {
                        inBracket = false;
                    }
                }
                continue;
            }
            if (inDoubleQuote) {
                cleanChars.push(ch);
                if (ch === '"') {
                    if (next === '"') {
                        cleanChars.push(next);
                        i++;
                    } else {
                        inDoubleQuote = false;
                    }
                }
                continue;
            }

            if (ch === '-' && next === '-') {
                inLineComment = true;
                i++;
                continue;
            }
            if (ch === '/' && next === '*') {
                inBlockComment = true;
                i++;
                continue;
            }
            if (ch === "'") {
                inSingleQuote = true;
                cleanChars.push("'");
                continue;
            }
            if (ch === '[') {
                inBracket = true;
                cleanChars.push(ch);
                continue;
            }
            if (ch === '"') {
                inDoubleQuote = true;
                cleanChars.push(ch);
                continue;
            }

            if (ch === '(') parenDepth++;
            else if (ch === ')') parenDepth--;
            cleanChars.push(ch);
        }

        return {
            unclosed: inSingleQuote || inBlockComment || inBracket || inDoubleQuote,
            parenDepth: parenDepth,
            cleanAbove: cleanChars.join('')
        };
    }

    function isNewLineStatementBoundary(model, position, stmtContext, textBeforeCursor, hasExplicitDotOnLine) {
        if (!stmtContext || position.lineNumber <= stmtContext.startLineNumber) return false;
        if (hasExplicitDotOnLine) return false;
        if (!/^\s*[a-zA-Z0-9_]*$/.test(textBeforeCursor || "")) return false;

        var prevLineIdx = position.lineNumber - 1;
        var prevLineLen = (model.getLineContent(prevLineIdx) || "").length;

        // Inspect from the most recent GO batch separator (capped for huge files) to detect
        // unclosed strings, block comments, or enclosing parens such as inside a CTE before ')'.
        var batchStartLine = Math.max(1, prevLineIdx - 200);
        for (var bi = prevLineIdx; bi >= batchStartLine; bi--) {
            if (/^\s*GO(?:\s+\d+)?\s*(?:--.*)?$/i.test(model.getLineContent(bi) || "")) {
                batchStartLine = bi + 1;
                break;
            }
        }
        if (batchStartLine <= prevLineIdx) {
            var batchRawAbove = model.getValueInRange({
                startLineNumber: batchStartLine,
                startColumn: 1,
                endLineNumber: prevLineIdx,
                endColumn: prevLineLen + 1
            });
            var batchInspected = inspectSqlBlockAbove(batchRawAbove);
            if (batchInspected.unclosed || batchInspected.parenDepth > 0) return false;
        }

        var startLine = Math.max(1, stmtContext.startLineNumber);
        var startCol = Math.max(1, stmtContext.startColumn || 1);
        var rawAbove = model.getValueInRange({
            startLineNumber: startLine,
            startColumn: startCol,
            endLineNumber: prevLineIdx,
            endColumn: prevLineLen + 1
        });

        var inspected = inspectSqlBlockAbove(rawAbove);
        if (inspected.unclosed || inspected.parenDepth !== 0) return false;

        var cleanAboveTrim = inspected.cleanAbove.trim();
        if (!cleanAboveTrim) return false;

        if (/^(?:;\s*)?INSERT(?:\s+INTO)?\s+(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?[a-zA-Z0-9_]+\]?(?:\s*\([\s\S]*?\))?\s*$/i.test(cleanAboveTrim)) {
            return false;
        }
        if (/^(?:;\s*)?UPDATE\b/i.test(cleanAboveTrim) && !/\bSET\b/i.test(cleanAboveTrim)) {
            return false;
        }
        if (/^(?:;\s*)?MERGE\b/i.test(cleanAboveTrim) && !/\bWHEN\b/i.test(cleanAboveTrim)) {
            return false;
        }

        var aboveLines = inspected.cleanAbove.split(/\r?\n/);
        var lastNonEmptyAbove = "";
        for (var li = aboveLines.length - 1; li >= 0; li--) {
            var trimmed = aboveLines[li].trim();
            if (trimmed) {
                lastNonEmptyAbove = trimmed;
                break;
            }
        }
        if (!lastNonEmptyAbove) return false;
        if (/;\s*$/.test(lastNonEmptyAbove)) return true;

        return !openAboveClauseEndRegex.test(lastNonEmptyAbove);
    }

    monaco.languages.registerCompletionItemProvider('sql', {
        triggerCharacters: ['.', "'", '[', ']', ' '],
        provideCompletionItems: function(model, position, context) {
            var lineContent = model.getLineContent(position.lineNumber);
            var textBeforeCursor = lineContent.substring(0, position.column - 1);

            var ctx = getSpHelptextContext(model, position);
            if (ctx) {
                var getParamInsertText = function(fullName) {
                    if (ctx.quoteChar === "'" || ctx.quoteChar === '"') {
                        return ctx.hasClosingQuote ? fullName : (fullName + ctx.quoteChar);
                    }
                    return "'" + fullName + "'";
                };

                var helpTextSuggestions = [];

                // 1. Stored Procedures
                if (window.sqlSps) {
                    window.sqlSps.forEach(sp => {
                        var unbracketed = sp.fullName.replace(/[\[\]]/g, "");
                        helpTextSuggestions.push({
                            label: sp.fullName,
                            kind: monaco.languages.CompletionItemKind.Method,
                            insertText: getParamInsertText(sp.fullName),
                            filterText: sp.fullName + " " + sp.name + " " + unbracketed,
                            sortText: String(sp.name.length).padStart(4, '0') + '_' + sp.name,
                            range: ctx.replaceRange,
                            detail: 'Stored Procedure'
                        });
                    });
                }

                // 2. Views
                if (window.sqlViews) {
                    window.sqlViews.forEach(v => {
                        var unbracketed = v.fullName.replace(/[\[\]]/g, "");
                        helpTextSuggestions.push({
                            label: v.fullName,
                            kind: monaco.languages.CompletionItemKind.Class,
                            insertText: getParamInsertText(v.fullName),
                            filterText: v.fullName + " " + v.name + " " + unbracketed,
                            sortText: String(v.name.length).padStart(4, '0') + '_' + v.name,
                            range: ctx.replaceRange,
                            detail: 'View'
                        });
                    });
                }

                // 3. Functions
                if (window.sqlFunctions) {
                    window.sqlFunctions.forEach(f => {
                        var unbracketed = f.fullName.replace(/[\[\]]/g, "");
                        helpTextSuggestions.push({
                            label: f.fullName,
                            kind: monaco.languages.CompletionItemKind.Function,
                            insertText: getParamInsertText(f.fullName),
                            filterText: f.fullName + " " + f.name + " " + unbracketed,
                            sortText: String(f.name.length).padStart(4, '0') + '_' + f.name,
                            range: ctx.replaceRange,
                            detail: 'Function'
                        });
                    });
                }

                return { suggestions: helpTextSuggestions };
            }

            // Suppress SQL keyword completions inside normal string literals (not sp_helptext)
            var quoteCount = (textBeforeCursor.match(/'/g) || []).length;
            if (quoteCount % 2 === 1) {
                return { suggestions: [] };
            }
            // Match something like "ou.id" or just "id"
            var match = textBeforeCursor.match(/([a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]*)?)$/);
            var fullTypedWord = match ? match[1] : "";
            var replaceRange = {
                startLineNumber: position.lineNumber,
                endLineNumber: position.lineNumber,
                startColumn: position.column - fullTypedWord.length,
                endColumn: position.column
            };

            var textUntilPosition = model.getValueInRange({
                startLineNumber: position.lineNumber,
                startColumn: 1,
                endLineNumber: position.lineNumber,
                endColumn: position.column
            });

            var matchWithDot = textUntilPosition.match(/(?:\[?[a-zA-Z0-9_]+\]?\.)\[?[a-zA-Z0-9_]*\]?$/);
            var matchBracketed = textUntilPosition.match(/\[[a-zA-Z0-9_]*\]?$/);
            if (matchWithDot) {
                replaceRange = {
                    startLineNumber: position.lineNumber,
                    endLineNumber: position.lineNumber,
                    startColumn: position.column - matchWithDot[0].length,
                    endColumn: position.column
                };
            } else if (matchBracketed) {
                replaceRange = {
                    startLineNumber: position.lineNumber,
                    endLineNumber: position.lineNumber,
                    startColumn: position.column - matchBracketed[0].length,
                    endColumn: position.column
                };
            }

            // Intelligent context detection scoped to active statement
            var stmtContext = getActiveStatementContext(model, position);
            var fullTextUntilPosition = stmtContext.textUntilCursor;
            var cleanTriggerText = stripCommentsAndStringsSql(fullTextUntilPosition);
            var clauseInfo = analyzeClauseContext(fullTextUntilPosition);

            var isSpaceTrigger = context && context.triggerCharacter === ' ';
            var isOnContext = /\bon\s*$/i.test(cleanTriggerText) || /\bon\s+[a-zA-Z0-9_\[\]\.]*$/i.test(cleanTriggerText);
            if (isSpaceTrigger) {
                var isTriggerKeywordBeforeSpace = /(?:\b(?:on|join|from|into|update|delete|where|having|set|by|select|and|or|values|exec|execute)\b|[,(]|insert(?:\s+into)?\s+(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?[a-zA-Z0-9_]+\]?\s*\([^)]*\))\s*$/i.test(cleanTriggerText)
                    || !!findActiveExecProcedure(cleanTriggerText);
                if (!isTriggerKeywordBeforeSpace) {
                    return { suggestions: [] };
                }
            }

            var scopeInfo = resolveStatementScope(stmtContext.statementText, fullTextUntilPosition, sqlNonAliasKw);
            var cleanStmtUntilCursor = scopeInfo.cleanUntilCursor;
            var hasBlockTableRefs = scopeInfo.activeTableRefs.length > 0;
            var hasExplicitDotOnLine = /\.[a-zA-Z0-9_]*$/.test(textBeforeCursor);
            var isSingleTableDeleteTarget = /^\s*DELETE(?:\s+TOP\s*\(\s*[^)]*\s*\))?(?:\s+FROM)?\s+(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?[a-zA-Z0-9_]*\]?$/i.test(cleanStmtUntilCursor);
            var isCompletedSingleTableDelete = /^\s*DELETE(?:\s+TOP\s*\(\s*[^)]*\s*\))?\s+(?:FROM\s+)?(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?[a-zA-Z0-9_]+\]?\s+(?:WITH\s*\(\s*[^)]*\s*\)\s+)?[a-zA-Z0-9_]*$/i.test(cleanStmtUntilCursor);
            clauseInfo.isCompletedSingleTableDelete = isCompletedSingleTableDelete;

            var isInsertContext = /(?:^|[\s;])INSERT(?:\s+INTO)?\s+[a-zA-Z0-9_\[\]\.]*$/i.test(cleanStmtUntilCursor)
                && cleanStmtUntilCursor.indexOf('(') === -1
                && !/\b(?:VALUES|SELECT)\b/i.test(cleanStmtUntilCursor);

            var suggestions = [];

            var isMidQueryClause = clauseInfo.clause !== 'SELECT' || hasBlockTableRefs || clauseInfo.inParens;
            var hasStartedStatement = /^\s*(?:SELECT|INSERT|UPDATE|DELETE|MERGE|WITH|EXEC|EXECUTE|CREATE|ALTER|DROP|TRUNCATE|DECLARE|SET|USE)\b/i.test(scopeInfo.scopeUntilCursorMasked);
            var canStartNewStmt = isNewLineStatementBoundary(model, position, stmtContext, textBeforeCursor, hasExplicitDotOnLine);
            var isFreshStatementContext = !isInsertContext && !isOnContext && !hasExplicitDotOnLine && !isMidQueryClause && !hasStartedStatement;
            var canShowAllSnippets = isFreshStatementContext || canStartNewStmt;

            // PRIORITY CHECK: Suppress suggestions when typing a short/explicit table alias on the same line,
            // while allowing 3+ char clause prefixes (e.g., FROM Orders WHE -> WHERE).
            // Never suppress for single-table DELETE FROM <table>, where T-SQL forbids aliases and WHERE follows.
            var hasDotOnCurrentLine = /\.[a-zA-Z0-9_]*$/.test(textBeforeCursor);
            if (!hasDotOnCurrentLine && isTypingTableAlias(textBeforeCursor, isCompletedSingleTableDelete)) {
                return { suggestions: [] };
            }

            var scanText = scopeInfo.scopeUntilCursorMasked || "";
            var matches = scanText.match(/\b[a-z_][a-z0-9_]*\b/ig);
            var suggestTables = true;
            var suggestColumns = true;
            var suggestSps = false;
            var suggestKeywords = true;

            var lastTableKeyword = null;
            var activeExecProc = (clauseInfo.clause !== 'INSERT_COLUMNS' && clauseInfo.clause !== 'VALUES')
                ? findActiveExecProcedure(scanText)
                : null;

            if (activeExecProc) {
                suggestTables = false;
                suggestColumns = false;
                suggestSps = false;
                suggestKeywords = false;
            } else if (clauseInfo.clause === 'INSERT_COLUMNS') {
                suggestTables = false;
                suggestColumns = true;
                suggestSps = false;
                suggestKeywords = false;
            } else if (clauseInfo.clause === 'VALUES') {
                suggestTables = false;
                suggestColumns = false;
                suggestSps = false;
                suggestKeywords = true;
            } else if (matches && matches.length > 0) {
                var tableKeywords = new Set(['from', 'join', 'into', 'insert', 'update', 'delete', 'table']);
                var columnKeywords = new Set(['select', 'where', 'on', 'by', 'having', 'set', 'and', 'or']);
                var spKeywords = new Set(['exec', 'execute']);

                for (var i = matches.length - 1; i >= 0; i--) {
                    var token = matches[i].toLowerCase();
                    if (spKeywords.has(token)) {
                        suggestTables = false;
                        suggestColumns = false;
                        suggestSps = true;
                        if (i >= matches.length - 2) suggestKeywords = false;
                        break;
                    } else if (tableKeywords.has(token)) {
                        lastTableKeyword = token;
                        var lastTableKwMatch = null;
                        var tableKwRegex = new RegExp('\\b' + token + '\\b', 'gi');
                        var tkwm;
                        while ((tkwm = tableKwRegex.exec(scanText)) !== null) {
                            lastTableKwMatch = tkwm;
                        }
                        var textAfterTableKw = lastTableKwMatch ? scanText.substring(lastTableKwMatch.index) : scanText;

                        var completedTableRegex = /(?:from|join|update|delete|into|table)\s+(?:(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?[a-zA-Z0-9_]+\]?|\(\s*\))(?:\s+|\s*\([^)]*\)\s+)/i;
                        var tableCompletedMatch = textAfterTableKw.match(completedTableRegex);
                        var hasCommaAfter = /(?:from|join)\s+[^;]*,\s*([a-zA-Z0-9_\[\]\.]*)$/i.test(textAfterTableKw);

                        if (tableCompletedMatch && !hasCommaAfter) {
                            suggestTables = false;
                            suggestColumns = false;
                            suggestSps = false;
                            suggestKeywords = true;
                        } else {
                            suggestTables = true;
                            suggestColumns = false;
                            suggestSps = false;
                            if (i >= matches.length - 2 && token !== 'delete') suggestKeywords = false;
                        }
                        break;
                    } else if (columnKeywords.has(token)) {
                        suggestTables = false;
                        suggestColumns = true;
                        suggestSps = false;
                        break;
                    }
                }
            }

            if (isInsertContext) {
                suggestTables = true;
                suggestColumns = false;
                suggestSps = false;
                suggestKeywords = false;
            }

            if (isOnContext) {
                suggestTables = false;
                suggestColumns = true;
                suggestSps = false;
                suggestKeywords = false;
            }

            var allowMidQueryClauseSnippets = !canShowAllSnippets
                && !activeExecProc
                && !isInsertContext
                && !isOnContext
                && !hasExplicitDotOnLine
                && !clauseInfo.inParens
                && suggestKeywords
                && !suggestTables
                && clauseInfo.clause !== 'SELECT'
                && clauseInfo.clause !== 'INSERT_COLUMNS'
                && clauseInfo.clause !== 'VALUES'
                && (
                    clauseInfo.clause === 'FROM'
                    || clauseInfo.clause === 'JOIN'
                    || clauseInfo.clause === 'GROUP BY'
                    || clauseInfo.clause === 'DELETE'
                    || clauseInfo.clause === 'UPDATE'
                    || ((clauseInfo.clause === 'WHERE' || clauseInfo.clause === 'HAVING' || clauseInfo.clause === 'ON' || clauseInfo.clause === 'SET') && clauseInfo.hasExpression)
                );

            if (canShowAllSnippets || allowMidQueryClauseSnippets) {
                if (window.sqlSnippets && window.sqlSnippets.length > 0) {
                    window.sqlSnippets.forEach(function(s) {
                        if (!canShowAllSnippets && !isClauseSqlSnippet(s.code)) return;
                        suggestions.push({
                            label: s.shortcut,
                            kind: monaco.languages.CompletionItemKind.Snippet,
                            insertText: s.code,
                            filterText: s.shortcut,
                            range: replaceRange,
                            detail: s.description || 'Snippet',
                            documentation: s.code,
                            insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                            sortText: '0000_0_' + s.shortcut
                        });
                    });
                } else if (canShowAllSnippets) {
                    suggestions.push({
                        label: 'ssf',
                        kind: monaco.languages.CompletionItemKind.Snippet,
                        insertText: 'SELECT * FROM $0',
                        filterText: 'ssf',
                        range: replaceRange,
                        detail: 'SELECT * FROM',
                        documentation: 'SELECT * FROM snippet',
                        insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                        sortText: '0000_0_ssf'
                    });
                }
            }

            var autoAlias = !!(window.userSettings && (window.userSettings.autoGenerateAliases === true || window.userSettings.AutoGenerateAliases === true)) &&
                            (lastTableKeyword === 'join' || (lastTableKeyword === 'from' && !isSingleTableDeleteTarget));
            var useAs = !!(window.userSettings && (window.userSettings.useAsKeyword === true || window.userSettings.UseAsKeyword === true));

            var existingAliases = new Set();
            if (autoAlias) {
                Object.keys(scopeInfo.aliasMap || {}).forEach(function(al) {
                    if (al) existingAliases.add(al.toUpperCase());
                });
                var aliasRegex = /(?:from|join|update)\s+(?:\[?[a-zA-Z0-9_]+\]?\.)*\[?[a-zA-Z0-9_]+\]?\s+(?:as\s+)?([a-zA-Z0-9_]+)/gi;
                var aMatch;
                while ((aMatch = aliasRegex.exec(scopeInfo.scopeMasked)) !== null) {
                    if (aMatch[1]) {
                        var u = aMatch[1].trim().toUpperCase();
                        if (!sqlNonAliasKw.has(u.toLowerCase())) {
                            existingAliases.add(u);
                        }
                    }
                }
            }

            var fkRelatedTables = (suggestTables && lastTableKeyword === 'join')
                ? buildFkRelatedTableSet(scopeInfo.activeTableRefs)
                : new Set();

            if (suggestTables && !isInsertContext && scopeInfo.cteMap) {
                Object.keys(scopeInfo.cteMap).forEach(function(cteKey) {
                    var cte = scopeInfo.cteMap[cteKey];
                    var cteInsText = cte.fullName;
                    var cteAlias = null;
                    if (autoAlias) {
                        cteAlias = window.generateTableAlias(cte.name, existingAliases);
                        cteInsText = cte.fullName + (useAs ? " AS " : " ") + cteAlias;
                    }
                    var cteFilterStr = cte.name + " [" + cte.name + "]" + (autoAlias && cteAlias ? (" " + cteAlias) : "");
                    suggestions.push({
                        label: cte.fullName,
                        kind: monaco.languages.CompletionItemKind.Class,
                        insertText: cteInsText,
                        filterText: cteFilterStr,
                        sortText: '0000_1_' + String(cte.name.length).padStart(4, '0') + '_' + cte.name,
                        range: replaceRange,
                        detail: 'CTE'
                    });
                });
            }

            if (suggestTables && window.sqlTables) {
                window.sqlTables.forEach(t => {
                    var insText = t.fullName;
                    var detailText = 'Table';
                    var alias = null;

                    if (isInsertContext) {
                        var cols = (t.insertColumns && t.insertColumns.length > 0) ? t.insertColumns : (t.columns || []);
                        var colList = cols.length > 0
                            ? cols.map(function(c) { return '    [' + c.replace(/[\[\]]/g, '') + ']'; }).join(',\n')
                            : '    /* ColumnList */';
                        var valList = cols.length > 0
                            ? cols.map(function(c) {
                                var paramName = c.replace(/[\[\]]/g, '').replace(/[^a-zA-Z0-9_]/g, '');
                                return '    @' + paramName;
                            }).join(',\n')
                            : '    /* Values */';

                        insText = t.fullName + '\n(\n' + colList + '\n)\nVALUES\n(\n' + valList + '\n);';
                        detailText = 'Table';
                    } else if (autoAlias) {
                        alias = window.generateTableAlias(t.name || t.fullName, existingAliases);
                        insText = t.fullName + (useAs ? " AS " : " ") + alias;
                        detailText = 'Table';
                    }

                    var filterStr = t.name + " [" + t.name + "] " + t.fullName + (t.schema ? (" " + t.schema + "." + t.name) : "") + (autoAlias && alias ? (" " + alias) : "");
                    var isFkMatch = lastTableKeyword === 'join' && (fkRelatedTables.has(normalizeTableName(t.fullName)) || fkRelatedTables.has(normalizeTableName(t.name)));
                    var tblSortPrefix = isFkMatch ? '0000_0_' : '0001_';

                    suggestions.push({
                        label: t.fullName,
                        kind: monaco.languages.CompletionItemKind.Class,
                        insertText: insText,
                        filterText: filterStr,
                        sortText: isInsertContext ? ('0001_' + t.name + '_' + t.fullName) : (tblSortPrefix + String(t.name.length).padStart(4, '0') + '_' + t.name + '_' + t.fullName),
                        range: replaceRange,
                        detail: detailText,
                        documentation: isInsertContext ? {
                            value: '```sql\nINSERT INTO ' + insText + '\n```'
                        } : undefined
                    });
                });
            }

            if (suggestTables && window.sqlViews) {
                window.sqlViews.forEach(v => {
                    var insText = v.fullName;
                    var detailText = 'View';
                    var alias = null;

                    if (isInsertContext) {
                        var cols = v.columns || [];
                        var colList = cols.length > 0
                            ? cols.map(function(c) { return '    [' + c.replace(/[\[\]]/g, '') + ']'; }).join(',\n')
                            : '    /* ColumnList */';
                        var valList = cols.length > 0
                            ? cols.map(function(c) {
                                var paramName = c.replace(/[\[\]]/g, '').replace(/[^a-zA-Z0-9_]/g, '');
                                return '    @' + paramName;
                            }).join(',\n')
                            : '    /* Values */';

                        insText = v.fullName + '\n(\n' + colList + '\n)\nVALUES\n(\n' + valList + '\n);';
                        detailText = 'View';
                    } else if (autoAlias) {
                        alias = window.generateTableAlias(v.name || v.fullName, existingAliases);
                        insText = v.fullName + (useAs ? " AS " : " ") + alias;
                        detailText = 'View';
                    }

                    var vFilterStr = v.name + " [" + v.name + "] " + v.fullName + (v.schema ? (" " + v.schema + "." + v.name) : "") + (autoAlias && alias ? (" " + alias) : "");
                    var isViewFkMatch = lastTableKeyword === 'join' && (fkRelatedTables.has(normalizeTableName(v.fullName)) || fkRelatedTables.has(normalizeTableName(v.name)));
                    var viewSortPrefix = isViewFkMatch ? '0000_0_' : '0001_';

                    suggestions.push({
                        label: v.fullName,
                        kind: monaco.languages.CompletionItemKind.Class,
                        insertText: insText,
                        filterText: vFilterStr,
                        sortText: isInsertContext ? ('0001_' + v.name + '_' + v.fullName) : (viewSortPrefix + String(v.name.length).padStart(4, '0') + '_' + v.name + '_' + v.fullName),
                        range: replaceRange,
                        detail: detailText,
                        documentation: isInsertContext ? {
                            value: '```sql\nINSERT INTO ' + insText + '\n```'
                        } : undefined
                    });
                });
            }

            if (suggestTables && window.sqlSynonyms) {
                window.sqlSynonyms.forEach(function(s) {
                    if (isTableOrViewSynonym(s)) {
                        var insText = s.fullName;
                        var alias = null;
                        if (!isInsertContext && autoAlias) {
                            alias = window.generateTableAlias(s.name || s.fullName, existingAliases);
                            insText = s.fullName + (useAs ? " AS " : " ") + alias;
                        }
                        var synFilterStr = s.name + " [" + s.name + "] " + s.fullName + (s.schema ? (" " + s.schema + "." + s.name) : "") + (autoAlias && alias ? (" " + alias) : "");
                        var isFkSyn = lastTableKeyword === 'join' && (fkRelatedTables.has(normalizeTableName(s.targetFullName)) || fkRelatedTables.has(normalizeTableName(s.fullName)));
                        var synSortPrefix = isFkSyn ? '0000_5_' : '0002_';
                        suggestions.push({
                            label: s.fullName,
                            kind: monaco.languages.CompletionItemKind.Reference,
                            insertText: insText,
                            filterText: synFilterStr,
                            sortText: isInsertContext ? ('0002_' + s.name + '_' + s.fullName) : (synSortPrefix + String(s.name.length).padStart(4, '0') + '_' + s.name + '_' + s.fullName),
                            range: replaceRange,
                            detail: 'Synonym (' + s.targetKind + ')'
                        });
                    } else if (!isInsertContext && s.targetKind === 'Function') {
                        var sfType = (s.functionType || "").toLowerCase();
                        if (sfType.indexOf('table') >= 0) {
                            suggestions.push({
                                label: s.fullName,
                                kind: monaco.languages.CompletionItemKind.Reference,
                                insertText: s.fullName + '($0)',
                                insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                                filterText: s.name + " [" + s.name + "] " + s.fullName + (s.schema ? (" " + s.schema + "." + s.name) : ""),
                                sortText: '0003_' + String(s.name.length).padStart(4, '0') + '_' + s.name,
                                range: replaceRange,
                                detail: 'Synonym (' + (s.functionType ? (s.functionType + ' ') : '') + 'Function)'
                            });
                        }
                    }
                });
            }

            if (suggestTables && !isInsertContext && window.sqlFunctions) {
                window.sqlFunctions.forEach(function(f) {
                    var fType = (f.functionType || "").toLowerCase();
                    if (fType.indexOf('table') >= 0) {
                        suggestions.push({
                            label: f.fullName,
                            kind: monaco.languages.CompletionItemKind.Function,
                            insertText: f.fullName + '($0)',
                            insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                            filterText: f.name + " " + f.fullName,
                            sortText: '0002_' + String(f.name.length).padStart(4, '0') + '_' + f.name,
                            range: replaceRange,
                            detail: f.functionType ? ('Function (' + f.functionType + ')') : 'Function'
                        });
                    }
                });
            }

            if (suggestColumns || suggestTables) {
                var aliasMap = scopeInfo.aliasMap;
                var outerAliasMap = scopeInfo.outerAliasMap || {};
                var activeTableRefs = scopeInfo.activeTableRefs;

                // Check if user is typing an alias or table dot (e.g., "o.")
                var dotMatch = textBeforeCursor.match(/([a-zA-Z0-9_]+)\.[a-zA-Z0-9_]*$/);
                var explicitTableName = null;
                var rawPrefix = "";
                if (dotMatch) {
                    rawPrefix = dotMatch[1];
                    var prefixLower = rawPrefix.toLowerCase();
                    var foundAliasKey = Object.keys(aliasMap).find(k => k.toLowerCase() === prefixLower);
                    if (foundAliasKey) {
                        explicitTableName = aliasMap[foundAliasKey];
                    } else {
                        var foundOuterKey = Object.keys(outerAliasMap).find(k => k.toLowerCase() === prefixLower);
                        explicitTableName = foundOuterKey ? outerAliasMap[foundOuterKey] : rawPrefix;
                    }
                    suggestKeywords = false;
                }

                if (suggestColumns) {
                    if (explicitTableName) {
                        // User explicitly typed "o." -> suggest only columns of that table/view/CTE/derived table
                        var matchedObjs = [];
                        var explicitNorm = normalizeTableName(explicitTableName);
                        var derivedTarget = (scopeInfo.derivedMap && scopeInfo.derivedMap[explicitNorm])
                            || (scopeInfo.outerDerivedMap && scopeInfo.outerDerivedMap[explicitNorm]);
                        var cteTarget = scopeInfo.cteMap ? scopeInfo.cteMap[explicitNorm] : null;
                        if (derivedTarget) {
                            matchedObjs.push(derivedTarget);
                        } else if (cteTarget) {
                            matchedObjs.push(cteTarget);
                        }
                        var collectDotTarget = function(t) {
                            if (tablesMatch(t.fullName, explicitTableName) || tablesMatch(t.name, explicitTableName)) {
                                matchedObjs.push(t);
                            }
                        };
                        if (matchedObjs.length === 0) {
                            if (window.sqlTables) window.sqlTables.forEach(collectDotTarget);
                            if (window.sqlViews) window.sqlViews.forEach(collectDotTarget);
                            if (matchedObjs.length === 0 && window.sqlSynonyms) {
                                window.sqlSynonyms.forEach(function(s) {
                                    if (isTableOrViewSynonym(s)) collectDotTarget(s);
                                });
                            }
                        }

                        var dotColItems = [];
                        var seenDotCols = new Set();
                        matchedObjs.forEach(function(tblObj) {
                            var keyColSet = buildKeyColumnSet(tblObj);
                            (tblObj.columns || []).forEach(function(c, colIdx) {
                                var cLower = c.toLowerCase();
                                if (seenDotCols.has(cLower)) return;
                                seenDotCols.add(cLower);
                                dotColItems.push({
                                    col: c,
                                    sortText: computeColumnSortText({
                                        clause: clauseInfo.clause,
                                        isOnContext: isOnContext,
                                        refPriorityIdx: 0,
                                        colIdx: colIdx,
                                        colName: c,
                                        qual: rawPrefix,
                                        alias: rawPrefix,
                                        isKeyCol: keyColSet.has(cLower),
                                        referencedCols: scopeInfo.referencedCols
                                    })
                                });
                            });
                        });

                        if (dotColItems.length === 0 && window.sqlColumns) {
                            window.sqlColumns.forEach(function(c, colIdx) {
                                dotColItems.push({
                                    col: c,
                                    sortText: '0050_' + String(colIdx).padStart(4, '0') + '_' + c
                                });
                            });
                        }

                        dotColItems.forEach(function(item) {
                            var c = item.col;
                            var cleanCol = c.replace(/[\[\]]/g, '');
                            var insText = matchBracketed ? (rawPrefix + ".[" + cleanCol + "]") : (rawPrefix + "." + c);
                            suggestions.push({
                                label: c,
                                kind: monaco.languages.CompletionItemKind.Field,
                                insertText: insText,
                                filterText: rawPrefix + "." + c + " " + c,
                                range: replaceRange,
                                detail: 'Column',
                                sortText: item.sortText
                            });
                        });
                    } else if (activeTableRefs.length > 0) {
                        // Smart Tiered Ranking & Alias Disambiguation for Block Tables
                        var hasMultipleTables = activeTableRefs.length > 1;
                        var seenQualifiedCols = new Set();

                        activeTableRefs.forEach(function(ref, refIdx) {
                            var refPriorityIdx = (isOnContext && hasMultipleTables)
                                ? (refIdx === activeTableRefs.length - 1 ? 0 : refIdx + 1)
                                : refIdx;
                            var keyColSet = buildKeyColumnSet(ref.tableObj);
                            var cols = (clauseInfo.clause === 'INSERT_COLUMNS' && ref.tableObj.insertColumns && ref.tableObj.insertColumns.length > 0)
                                ? ref.tableObj.insertColumns
                                : (ref.tableObj.columns || []);

                            cols.forEach(function(col, colIdx) {
                                var qual = ref.qualifier;
                                var shouldQualify = hasMultipleTables || !!ref.alias;
                                var qualifiedName = shouldQualify && qual ? (qual + "." + col) : col;
                                var dedupeKey = qualifiedName.toLowerCase();
                                if (seenQualifiedCols.has(dedupeKey)) return;
                                seenQualifiedCols.add(dedupeKey);

                                var cleanCol = col.replace(/[\[\]]/g, '');
                                var insertColText = matchBracketed
                                    ? (shouldQualify && qual ? (qual + ".[" + cleanCol + "]") : ("[" + cleanCol + "]"))
                                    : qualifiedName;

                                var filterStr = col + " " + qualifiedName + " [" + col + "]" + (ref.alias ? (" " + ref.alias + "." + col) : "");

                                suggestions.push({
                                    label: qualifiedName,
                                    kind: monaco.languages.CompletionItemKind.Field,
                                    insertText: insertColText,
                                    filterText: filterStr,
                                    range: replaceRange,
                                    detail: 'Column',
                                    sortText: computeColumnSortText({
                                        clause: clauseInfo.clause,
                                        isOnContext: isOnContext,
                                        refPriorityIdx: refPriorityIdx,
                                        colIdx: colIdx,
                                        colName: col,
                                        qual: qual,
                                        alias: ref.alias,
                                        isKeyCol: keyColSet.has(col.toLowerCase()),
                                        referencedCols: scopeInfo.referencedCols
                                    })
                                });
                            });
                        });
                    } else {
                        var allTokens = scopeInfo.scopeMasked.match(/[a-zA-Z0-9_\[\]\.]+/g) || [];
                        var tokenSet = new Set(allTokens.map(x => x.toLowerCase()));

                        var activeColumns = new Set();
                        var hasMatchedTables = false;
                        var matchedPhysicalKeys = new Set();

                        var checkTableMatch = (t, isPhysical) => {
                            var tLower = t.fullName.toLowerCase();
                            var nameLower = t.name.toLowerCase();
                            var bracketName = "[" + nameLower + "]";

                            if (tokenSet.has(tLower) || tokenSet.has(nameLower) || tokenSet.has(bracketName)) {
                                if (!isPhysical && (matchedPhysicalKeys.has(tLower) || matchedPhysicalKeys.has(nameLower))) {
                                    return;
                                }
                                hasMatchedTables = true;
                                if (isPhysical) {
                                    matchedPhysicalKeys.add(tLower);
                                    matchedPhysicalKeys.add(nameLower);
                                }
                                if (t.columns && Array.isArray(t.columns)) {
                                    t.columns.forEach(c => activeColumns.add(c));
                                }
                            }
                        };

                        if (window.sqlTables) window.sqlTables.forEach(t => checkTableMatch(t, true));
                        if (window.sqlViews) window.sqlViews.forEach(v => checkTableMatch(v, true));
                        if (window.sqlSynonyms) {
                            window.sqlSynonyms.forEach(function(s) {
                                if (isTableOrViewSynonym(s)) checkTableMatch(s, false);
                            });
                        }

                        var columnsToSuggest = (hasMatchedTables && activeColumns.size > 0)
                            ? Array.from(activeColumns)
                            : (window.sqlColumns || []);

                        columnsToSuggest.forEach((c, colIdx) => {
                            suggestions.push({
                                label: c,
                                kind: monaco.languages.CompletionItemKind.Field,
                                insertText: rawPrefix ? (rawPrefix + "." + c) : c,
                                filterText: rawPrefix ? (rawPrefix + "." + c) : c,
                                range: replaceRange,
                                detail: 'Column',
                                sortText: '0050_' + String(colIdx).padStart(4, '0') + '_' + c
                            });
                        });
                    }

                    // Suggest aliases if not after a dot
                    if (!explicitTableName) {
                        Object.keys(aliasMap).forEach(alias => {
                            suggestions.push({
                                label: alias,
                                kind: monaco.languages.CompletionItemKind.Variable,
                                insertText: alias,
                                filterText: alias,
                                range: replaceRange,
                                detail: 'Alias',
                                sortText: '0010_' + alias
                            });
                        });
                    }

                    // Provide JOIN ON Relationship Snippets (kept at very top with 0000_00_0_)
                    var scopeJoinText = scopeInfo.scopeUntilCursorMasked || "";
                    var joinWordMatches = [];
                    var joinWordRegex = /\bjoin\b/gi;
                    var jwm;
                    while ((jwm = joinWordRegex.exec(scopeJoinText)) !== null) {
                        joinWordMatches.push(jwm.index);
                    }
                    var lastJoinIndex = joinWordMatches.length > 0 ? joinWordMatches[joinWordMatches.length - 1] : -1;
                    if (lastJoinIndex >= 0 && (window.sqlTables || window.sqlViews || scopeInfo.cteList.length > 0)) {
                        var joinSegment = scopeJoinText.substring(lastJoinIndex);
                        var onMatch = joinSegment.match(/^join\s+([a-zA-Z0-9_\[\]\.]+)(?:\s+(?:as\s+)?([a-zA-Z0-9_\[\]]+))?(?:\s+with\s*\([^)]*\))?\s+on\s*([a-zA-Z0-9_\[\]\.]*)$/i);
                        if (onMatch) {
                            var joinTableRaw = onMatch[1];
                            var rawJoinAlias = (onMatch[2] || "").trim();
                            var cleanJoinAlias = rawJoinAlias.replace(/[\[\]]/g, '');
                            var joinAlias = (cleanJoinAlias && !sqlNonAliasKw.has(cleanJoinAlias.toLowerCase())) ? cleanJoinAlias : "";
                            var typedRel = onMatch[3] || "";

                            var matchedTable = resolveTableOrView(joinTableRaw, scopeInfo.cteMap);
                            if (matchedTable && matchedTable.relations && Array.isArray(matchedTable.relations)) {
                                var textPriorToJoin = scopeJoinText.substring(0, lastJoinIndex);
                                var queryTables = [];
                                var tableDefRegex = /(?:from|join)\s+([a-zA-Z0-9_\[\]\.]+)(?:\s+(?:as\s+)?([a-zA-Z0-9_\[\]]+))?/gi;
                                var tMatch;
                                while ((tMatch = tableDefRegex.exec(textPriorToJoin)) !== null) {
                                    var rawTbl = tMatch[1];
                                    var rawAl = (tMatch[2] || "").trim().replace(/[\[\]]/g, '');
                                    var alias = (rawAl && !sqlNonAliasKw.has(rawAl.toLowerCase())) ? rawAl : null;
                                    var targetObj = resolveTableOrView(rawTbl, scopeInfo.cteMap);
                                    queryTables.push({
                                        rawTable: rawTbl,
                                        alias: alias,
                                        targetObj: targetObj
                                    });
                                }

                                var relReplaceRange = {
                                    startLineNumber: position.lineNumber,
                                    endLineNumber: position.lineNumber,
                                    startColumn: position.column - typedRel.length,
                                    endColumn: position.column
                                };

                                var leftDisplayName = joinAlias || (matchedTable.name || matchedTable.fullName);
                                if (!joinAlias) {
                                    var joinRevAlias = Object.keys(aliasMap).find(k => tablesMatch(aliasMap[k], joinTableRaw));
                                    if (joinRevAlias) leftDisplayName = joinRevAlias;
                                }
                                var seenConds = new Set();

                                queryTables.forEach(targetEntry => {
                                    var rightDisplayName = targetEntry.alias;
                                    if (!rightDisplayName) {
                                        var revAlias = Object.keys(aliasMap).find(k => tablesMatch(aliasMap[k], targetEntry.rawTable));
                                        rightDisplayName = revAlias || targetEntry.rawTable;
                                    }

                                    // 1. Direct relations on matchedTable (newly joined table first)
                                    if (matchedTable.relations && Array.isArray(matchedTable.relations)) {
                                        matchedTable.relations.forEach(r => {
                                            var targetMatches = tablesMatch(targetEntry.rawTable, r.toTable)
                                                || (targetEntry.targetObj && targetEntry.targetObj.targetFullName && tablesMatch(targetEntry.targetObj.targetFullName, r.toTable));
                                            if (targetMatches) {
                                                var cond1 = leftDisplayName + "." + r.fromCol + " = " + rightDisplayName + "." + r.toCol;
                                                if (!seenConds.has(cond1)) {
                                                    seenConds.add(cond1);
                                                    suggestions.push({
                                                        label: cond1,
                                                        kind: monaco.languages.CompletionItemKind.Snippet,
                                                        insertText: cond1,
                                                        filterText: typedRel ? (typedRel + " " + cond1 + " " + r.fromCol) : (cond1 + " " + r.fromCol),
                                                        sortText: '0000_00_0_' + cond1,
                                                        range: relReplaceRange,
                                                        detail: 'Relation'
                                                    });
                                                }
                                            }
                                        });
                                    }

                                    // 2. Bidirectional check: relations on targetEntry (still keep newly joined table first)
                                    if (targetEntry.targetObj && targetEntry.targetObj.relations && Array.isArray(targetEntry.targetObj.relations)) {
                                        targetEntry.targetObj.relations.forEach(r => {
                                            var matchedMatches = tablesMatch(matchedTable.fullName, r.toTable)
                                                || tablesMatch(matchedTable.name, r.toTable)
                                                || (matchedTable.targetFullName && tablesMatch(matchedTable.targetFullName, r.toTable));
                                            if (matchedMatches) {
                                                var cond1 = leftDisplayName + "." + r.toCol + " = " + rightDisplayName + "." + r.fromCol;
                                                if (!seenConds.has(cond1)) {
                                                    seenConds.add(cond1);
                                                    suggestions.push({
                                                        label: cond1,
                                                        kind: monaco.languages.CompletionItemKind.Snippet,
                                                        insertText: cond1,
                                                        filterText: typedRel ? (typedRel + " " + cond1 + " " + r.toCol) : (cond1 + " " + r.toCol),
                                                        sortText: '0000_00_0_' + cond1,
                                                        range: relReplaceRange,
                                                        detail: 'Relation'
                                                    });
                                                }
                                            }
                                        });
                                    }
                                });
                            }
                        }
                    }
                }
            }

            if (activeExecProc && (!canStartNewStmt || /^\s*@/.test(textBeforeCursor)) && activeExecProc.matchedSp && Array.isArray(activeExecProc.matchedSp.parameters)) {
                var afterCommaSeg = activeExecProc.afterProc.split(',').pop() || "";
                var awaitingParamValue = /=/.test(afterCommaSeg);
                if (!awaitingParamValue) {
                    var usedParamSet = new Set();
                    var usedRegex = /(@[a-zA-Z0-9_]+)\s*=/gi;
                    var upm;
                    while ((upm = usedRegex.exec(activeExecProc.afterProc)) !== null) {
                        usedParamSet.add(upm[1].toLowerCase());
                    }

                    var paramMatch = textBeforeCursor.match(/@[a-zA-Z0-9_]*$/);
                    var paramReplaceRange = paramMatch ? {
                        startLineNumber: position.lineNumber,
                        endLineNumber: position.lineNumber,
                        startColumn: position.column - paramMatch[0].length,
                        endColumn: position.column
                    } : replaceRange;

                    activeExecProc.matchedSp.parameters.forEach(function(p, pIdx) {
                        if (!p || !p.name || usedParamSet.has(p.name.toLowerCase())) return;
                        suggestions.push({
                            label: p.name,
                            kind: monaco.languages.CompletionItemKind.Property,
                            insertText: p.name + ' = ',
                            filterText: p.name + ' ' + p.name.replace(/^@/, ''),
                            sortText: '0001_' + String(pIdx).padStart(3, '0') + '_' + p.name,
                            range: paramReplaceRange,
                            detail: p.type ? ('Parameter (' + p.type + ')') : 'Parameter'
                        });
                    });
                }
            }

            if (suggestSps) {
                var pushSpSuggestion = function(sp, detailText, kindVal, sortPrefix) {
                    var paramsText = '';
                    if (sp.parameters && sp.parameters.length > 0) {
                        paramsText = '\n' + sp.parameters.map(p => `    ${p.name} = , /* ${p.type} */`).join('\n');
                    }
                    suggestions.push({
                        label: sp.fullName,
                        kind: kindVal,
                        insertText: sp.fullName + paramsText,
                        filterText: sp.name + " [" + sp.name + "] " + sp.fullName + (sp.schema ? (" " + sp.schema + "." + sp.name) : ""),
                        sortText: sortPrefix + String(sp.name.length).padStart(4, '0') + '_' + sp.name + '_' + sp.fullName,
                        range: replaceRange,
                        detail: detailText
                    });
                };

                if (window.sqlSps) {
                    window.sqlSps.forEach(function(sp) {
                        pushSpSuggestion(sp, 'Stored Procedure', monaco.languages.CompletionItemKind.Method, '');
                    });
                }
                if (window.sqlSynonyms) {
                    window.sqlSynonyms.forEach(function(s) {
                        if (s.targetKind === 'Procedure') {
                            pushSpSuggestion(s, 'Synonym (Stored Procedure)', monaco.languages.CompletionItemKind.Reference, 'zzz_syn_');
                        }
                    });
                }
            }

            var isExplicitSpPrefix = (!activeExecProc || canStartNewStmt) && (fullTypedWord.toLowerCase().startsWith('sp_') || fullTypedWord.toLowerCase() === 'sp');
            if (suggestSps || isExplicitSpPrefix) {
                systemProcedures.forEach(sp => {
                    var item = {
                        label: sp.fullName,
                        kind: monaco.languages.CompletionItemKind.Method,
                        insertText: sp.snippet,
                        insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                        filterText: sp.name + " " + sp.fullName,
                        sortText: '0_' + sp.name,
                        range: replaceRange,
                        detail: sp.detail,
                        documentation: { value: sp.doc }
                    };
                    if (sp.triggerSuggest) {
                        item.command = {
                            id: 'editor.action.triggerSuggest',
                            title: 'Trigger Suggest'
                        };
                    }
                    suggestions.push(item);
                });
            }

            var isFunctionExprContext = !activeExecProc
                && !isInsertContext
                && !isOnContext
                && !hasExplicitDotOnLine
                && clauseInfo.clause !== 'INSERT_COLUMNS'
                && clauseInfo.clause !== 'GROUP BY'
                && (suggestColumns || clauseInfo.clause === 'VALUES');

            if (isFunctionExprContext) {
                if (window.sqlFunctions) {
                    window.sqlFunctions.forEach(function(f) {
                        var fType = (f.functionType || "").toLowerCase();
                        if (fType.indexOf('table') >= 0) return;
                        suggestions.push({
                            label: f.fullName,
                            kind: monaco.languages.CompletionItemKind.Function,
                            insertText: f.fullName + '($0)',
                            insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                            filterText: f.name + " " + f.fullName,
                            sortText: '0080_' + String(f.name.length).padStart(4, '0') + '_' + f.name,
                            range: replaceRange,
                            detail: f.functionType ? ('Function (' + f.functionType + ')') : 'Function'
                        });
                    });
                }

                if (window.sqlSynonyms) {
                    window.sqlSynonyms.forEach(function(s) {
                        if (s.targetKind !== 'Function') return;
                        var fType = (s.functionType || "").toLowerCase();
                        if (fType.indexOf('table') >= 0) return;
                        suggestions.push({
                            label: s.fullName,
                            kind: monaco.languages.CompletionItemKind.Reference,
                            insertText: s.fullName + '($0)',
                            insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                            filterText: s.name + " [" + s.name + "] " + s.fullName + (s.schema ? (" " + s.schema + "." + s.name) : ""),
                            sortText: '0081_' + String(s.name.length).padStart(4, '0') + '_' + s.name,
                            range: replaceRange,
                            detail: s.functionType ? ('Synonym (Function - ' + s.functionType + ')') : 'Synonym (Function)'
                        });
                    });
                }

                sqlBuiltinFunctions.forEach(function(fn) {
                    suggestions.push({
                        label: fn.name,
                        kind: monaco.languages.CompletionItemKind.Function,
                        insertText: fn.snippet,
                        insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                        filterText: fn.name,
                        sortText: '0085_' + fn.name,
                        range: replaceRange,
                        detail: fn.detail
                    });
                });
            }

            if (suggestKeywords || canStartNewStmt || isFreshStatementContext) {
                var sqlKeywordsList = suggestKeywords ? getContextualKeywords(clauseInfo).slice() : [];
                if (canStartNewStmt || isFreshStatementContext) {
                    var seenKwSet = new Set(sqlKeywordsList.map(function(k) { return k.toUpperCase(); }));
                    sqlStarterKeywordsList.forEach(function(sk) {
                        if (!seenKwSet.has(sk.toUpperCase())) {
                            seenKwSet.add(sk.toUpperCase());
                            sqlKeywordsList.push(sk);
                        }
                    });
                }
                sqlKeywordsList.forEach(function(kw, kwIdx) {
                    suggestions.push({
                        label: kw,
                        kind: monaco.languages.CompletionItemKind.Keyword,
                        insertText: kw,
                        filterText: kw,
                        range: replaceRange,
                        detail: 'Keyword',
                        sortText: '0100_' + String(kwIdx).padStart(3, '0') + '_' + kw
                    });
                });
            }

            return { suggestions: suggestions };
        },
        resolveCompletionItem: async function(item, token) {
            var isDocDetail = item.detail === 'Table'
                || item.detail === 'View'
                || item.detail === 'Stored Procedure'
                || (item.detail && (item.detail.startsWith('Function') || item.detail.startsWith('Synonym (')));
            if (window.sqlDotNetHelper && isDocDetail) {
                try {
                    let doc = await window.sqlDotNetHelper.invokeMethodAsync('GetSchemaDocumentation', item.label);
                    if (doc) {
                        // Pass documentation as a direct markdown string object
                        item.documentation = { value: doc };
                    }
                } catch (e) { 
                    console.error("ResolveCompletionItem error:", e); 
                }
            }
            return item;
        }
    });

    monaco.languages.registerHoverProvider('sql', {
        provideHover: async function(model, position) {
            var lineContent = model.getLineContent(position.lineNumber);
            var col = position.column - 1;
            
            var start = col;
            while(start > 0 && /[\w\.\[\]]/.test(lineContent[start - 1])) {
                start--;
            }
            var end = col;
            while(end < lineContent.length && /[\w\.\[\]]/.test(lineContent[end])) {
                end++;
            }
            var objectName = lineContent.substring(start, end);
            if (!objectName) return null;

            if (objectName.toLowerCase() === 'sp_helptext') {
                return {
                    contents: [
                        { value: '**System Stored Procedure:** `sp_helptext`' },
                        { value: 'Displays the definition of a user-defined rule, default, unencrypted stored procedure, user-defined function, trigger, computed column, CHECK constraint, view, or system object.' }
                    ]
                };
            }

            if (window.isModelOwnedByQueryRunner && window.isModelOwnedByQueryRunner(model)) {
                return null;
            }

            if (!window.sqlDotNetHelper) {
                return null;
            }

            try {
                let doc = await window.sqlDotNetHelper.invokeMethodAsync('GetSchemaDocumentation', objectName);
                if (doc) {
                    return { contents: [ { value: doc } ] };
                }
            } catch (e) { 
                console.error("HoverProvider error:", e); 
            }
            return null;
        }
    });

    // Auto-capitalize SQL keywords on space
    if (!window.sqlEditorAutoCapitalizeAttached) {
        window.sqlEditorAutoCapitalizeAttached = true;
        
        var sqlKeywords = new Set([
            'select', 'from', 'where', 'and', 'or', 'insert', 'into', 'values', 
            'update', 'set', 'delete', 'inner', 'join', 'left', 'right', 'outer', 
            'on', 'as', 'order', 'group', 'by', 'having', 'top', 'distinct', 
            'null', 'is', 'not', 'asc', 'desc', 'like', 'in', 'between', 'exists', 
            'cast', 'convert', 'create', 'alter', 'drop', 'table', 'view', 
            'procedure', 'exec', 'execute', 'begin', 'end', 'declare', 'if', 
            'else', 'while', 'return', 'print', 'count', 'sum', 'min', 'max', 'avg',
            'with', 'over', 'partition', 'union', 'all', 'any', 'some', 'case', 'when', 'then'
        ]);

        function attachAutoCapitalize(editor) {
            editor.onKeyUp(function(e) {
                if (e.browserEvent.key === ' ') {
                    var position = editor.getPosition();
                    var model = editor.getModel();
                    if (!model || model.getLanguageId() !== 'sql') return;
                    
                    var wordInfo = model.getWordAtPosition({
                        lineNumber: position.lineNumber,
                        column: Math.max(1, position.column - 1)
                    });
                    
                    if (wordInfo && wordInfo.word) {
                        var wLower = wordInfo.word.toLowerCase();
                        if (sqlKeywords.has(wLower) && wordInfo.word !== wLower.toUpperCase()) {
                            var range = new monaco.Range(
                                position.lineNumber, 
                                wordInfo.startColumn, 
                                position.lineNumber, 
                                wordInfo.endColumn
                            );
                            editor.executeEdits('auto-capitalize', [{
                                range: range,
                                text: wLower.toUpperCase(),
                                forceMoveMarkers: true
                            }]);
                        }
                    }
                }
            });
        }

        window.setupEditorInstance = function(editor) {
            if (!editor) return;

            if (window.ensureSqlFormattingProviderRegistered) {
                window.ensureSqlFormattingProviderRegistered();
            }
            if (window.attachQueryBlockExecutor) {
                window.attachQueryBlockExecutor(editor);
            }
            if (window.attachInsertPairHighlighter) {
                window.attachInsertPairHighlighter(editor);
            }
            if (window.attachSchemaHoverPopup) {
                window.attachSchemaHoverPopup(editor);
            }

            if (typeof window.applyGlobalEditorDefaults === 'function') {
                window.applyGlobalEditorDefaults(editor);
            }
            try {
                var copyWithSyntax = typeof window.editorCopyWithSyntaxHighlighting === 'boolean'
                    ? window.editorCopyWithSyntaxHighlighting
                    : true;
                editor.updateOptions({
                    copyWithSyntaxHighlighting: copyWithSyntax,
                    quickSuggestions: {
                        other: true,
                        comments: false,
                        strings: true
                    },
                    acceptSuggestionOnEnter: 'on',
                    wordBasedSuggestions: 'off',
                    suggest: {
                        showWords: false,
                        snippetsPreventQuickSuggestions: false
                    }
                });
            } catch (e) { }

            // Unified Ctrl+V paste routed through Monaco's native paste engine + WebView2/.NET clipboard bridge
            if (!editor.getAction('custom-paste-action')) {
                try {
                    editor.addAction({
                        id: 'custom-paste-action',
                        precondition: 'editorTextFocus',
                        label: 'Paste',
                        keybindings: [
                            monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyV
                        ],
                        run: async function(ed) {
                            if (typeof window.isExternalTextInputElement === 'function' &&
                                window.isExternalTextInputElement(document.activeElement)) {
                                return;
                            }
                            if (typeof window.pasteIntoMonacoEditor === 'function') {
                                await window.pasteIntoMonacoEditor(ed);
                                return;
                            }
                            if (typeof ed.hasTextFocus === 'function' && !ed.hasTextFocus() && typeof ed.focus === 'function') {
                                ed.focus();
                            }
                            if (typeof window.readClipboardText === 'function') {
                                var text = await window.readClipboardText();
                                if (text) {
                                    ed.trigger('keyboard', 'paste', { text: text });
                                }
                            }
                        }
                    });
                } catch (e) { }
            }

            // Save as Snippet in context menu
            if (!editor.getAction('save-as-snippet')) {
                try {
                    editor.addAction({
                        id: 'save-as-snippet',
                        label: 'Save as Snippet (Alt+S)',
                        keybindings: [
                            monaco.KeyMod.Alt | monaco.KeyCode.KeyS
                        ],
                        contextMenuGroupId: '9_cutcopypaste',
                        contextMenuOrder: 4,
                        run: function(ed) {
                            if (window.globalShortcuts && window.globalShortcuts.queryRunnerInstance) {
                                window.globalShortcuts.queryRunnerInstance.invokeMethodAsync('OpenSaveSnippetModal');
                            }
                        }
                    });
                } catch (e) { }
            }

            // Toggle Results Pane (Ctrl+R)
            if (!editor.getAction('toggle-results-pane')) {
                try {
                    editor.addAction({
                        id: 'toggle-results-pane',
                        label: 'Toggle Results Pane (Ctrl+R)',
                        keybindings: [
                            monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyR
                        ],
                        run: function(ed) {
                            if (window.globalShortcuts && window.globalShortcuts.queryRunnerInstance) {
                                window.globalShortcuts.queryRunnerInstance.invokeMethodAsync('ToggleMinimizeFromShortcut');
                            }
                        }
                    });
                } catch (e) { }
            }

            // Toggle Comment in context menu & keyboard chords
            if (!editor.getAction('toggle-comment-action')) {
                try {
                    editor.addAction({
                        id: 'toggle-comment-action',
                        label: 'Toggle Comment (Ctrl+/)',
                        keybindings: [
                            monaco.KeyMod.CtrlCmd | monaco.KeyCode.Slash,
                            monaco.KeyMod.chord(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyK, monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyC)
                        ],
                        contextMenuGroupId: '1_modification',
                        contextMenuOrder: 2,
                        run: function(ed) {
                            ed.trigger('keyboard', 'editor.action.commentLine', null);
                        }
                    });
                } catch (e) { }
            }

            // Format SQL in context menu & keyboard chords (SSMS Ctrl+K,Ctrl+D & Redgate Ctrl+K,Ctrl+Y)
            if (!editor.getAction('format-sql-action')) {
                try {
                    editor.addAction({
                        id: 'format-sql-action',
                        label: 'Format SQL (Ctrl+K, Ctrl+D)',
                        keybindings: [
                            monaco.KeyMod.chord(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyK, monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyD),
                            monaco.KeyMod.chord(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyK, monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyY)
                        ],
                        contextMenuGroupId: '1_modification',
                        contextMenuOrder: 3,
                        run: function(ed) {
                            try {
                                var model = ed.getModel();
                                if (model && model.getLanguageId() === 'sql') {
                                    Promise.resolve(window.formatSqlEditor(ed)).catch(function () { });
                                } else {
                                    ed.trigger('keyboard', 'editor.action.formatDocument', null);
                                }
                            } catch (err) { }
                        }
                    });
                } catch (e) { }
            }

            if (!editor.__listenersAttached) {
                editor.__listenersAttached = true;

                editor.onKeyUp(function(e) {
                    try {
                        var pos = editor.getPosition();
                        var model = editor.getModel();
                        if (model && model.getLanguageId() === 'sql') {
                            if (e.browserEvent.key === 'Backspace' || e.browserEvent.key === 'Delete') {
                                var ctx = getSpHelptextContext(model, pos);
                                if (ctx) {
                                    editor.trigger('keyboard', 'editor.action.triggerSuggest', {});
                                }
                            } else if (e.browserEvent.key === ' ' || e.browserEvent.code === 'Space' || /^[a-zA-Z0-9_.]$/.test(e.browserEvent.key)) {
                                var lineContent = model.getLineContent(pos.lineNumber);
                                var textBefore = lineContent.substring(0, pos.column - 1);
                                var checkRange = {
                                    startLineNumber: Math.max(1, pos.lineNumber - 2),
                                    startColumn: 1,
                                    endLineNumber: pos.lineNumber,
                                    endColumn: pos.column
                                };
                                var textBeforeMulti = model.getValueInRange(checkRange);
                                if (/\bon\s+[a-zA-Z0-9_.]*$/i.test(textBefore) || /\bon\s+[a-zA-Z0-9_.]*$/i.test(textBeforeMulti)) {
                                    editor.trigger('keyboard', 'editor.action.triggerSuggest', {});
                                }
                            }
                        }
                    } catch (err) { }
                });

                editor.onDidFocusEditorText(function() {
                    try {
                        var pos = editor.getPosition();
                        var model = editor.getModel();
                        if (model && model.getLanguageId() === 'sql') {
                            var ctx = getSpHelptextContext(model, pos);
                            if (ctx) {
                                editor.trigger('focus', 'editor.action.triggerSuggest', {});
                            }
                        }
                    } catch (err) { }
                });

                editor.onDidChangeModelContent(function() {
                    try {
                        if (editor.__hasFormatSyntaxMarkers) {
                            window.clearSqlFormatMarkers(editor);
                        }
                    } catch (err) { }
                });

                attachAutoCapitalize(editor);
            }
        };

        monaco.editor.onDidCreateEditor(window.setupEditorInstance);
        var editors = monaco.editor.getEditors();
        if (editors) {
            editors.forEach(window.setupEditorInstance);
        }
    }
};

window.configureQueryEditor = function(editorId) {
    if (typeof monaco === 'undefined' || !monaco.editor) return;
    var editors = monaco.editor.getEditors();
    var editor = null;
    if (editorId) {
        for (var i = 0; i < editors.length; i++) {
            var c = editors[i].getContainerDomNode();
            if (c && (c.id === editorId || (c.closest && c.closest('#' + editorId)))) {
                editor = editors[i];
                break;
            }
        }
    }
    if (!editor && editors.length > 0) {
        editor = editors[0];
    }
    if (editor && window.attachQueryBlockExecutor) {
        window.attachQueryBlockExecutor(editor);
    }
    if (editor && window.attachInsertPairHighlighter) {
        window.attachInsertPairHighlighter(editor);
    }
    if (editor && window.attachSchemaHoverPopup) {
        window.attachSchemaHoverPopup(editor);
    }
    if (editor && window.setupEditorInstance) {
        window.setupEditorInstance(editor);
    }
};

(function initSchemaHoverPopup() {
    var skippedHoverWords = new Set([
        'select', 'from', 'where', 'join', 'inner', 'left', 'right', 'full', 'outer', 'cross',
        'on', 'and', 'or', 'not', 'in', 'exists', 'between', 'like', 'is', 'null', 'as',
        'by', 'group', 'order', 'having', 'asc', 'desc', 'top', 'distinct', 'union', 'all',
        'insert', 'into', 'values', 'update', 'set', 'delete', 'merge', 'using', 'when',
        'matched', 'then', 'else', 'case', 'end', 'begin', 'declare', 'exec', 'execute',
        'create', 'alter', 'drop', 'table', 'view', 'procedure', 'proc', 'function', 'trigger',
        'with', 'nolock', 'if', 'while', 'return', 'print', 'go', 'dbo', 'sp_helptext'
    ]);

    var hoverState = {
        cardEl: null,
        headerBadgeEl: null,
        headerNameEl: null,
        copyBtnEl: null,
        tabsEl: null,
        colTabBtnEl: null,
        scriptTabBtnEl: null,
        bodyEl: null,
        dwellTimer: null,
        hideTimer: null,
        copyResetTimer: null,
        requestSeq: 0,
        isVisible: false,
        activeKey: null,
        pendingKey: null,
        currentEditor: null,
        currentAnchor: null,
        currentData: null,
        activeTab: 'columns',
        globalEscAttached: false,
        isPointerInside: false,
        columnFilter: ''
    };

    function isMainQueryEditor(editor) {
        try {
            if (!editor || typeof editor.getContainerDomNode !== 'function') return false;
            var container = editor.getContainerDomNode();
            return !!(container && (
                container.id === 'query-editor' ||
                (container.parentElement && container.parentElement.id === 'query-editor') ||
                (container.closest && container.closest('#query-editor'))
            ));
        } catch (e) {
            return false;
        }
    }

    window.isModelOwnedByQueryRunner = function (model) {
        try {
            if (!model || typeof monaco === 'undefined' || !monaco.editor) return false;
            var editors = monaco.editor.getEditors();
            for (var i = 0; i < editors.length; i++) {
                if (isMainQueryEditor(editors[i]) && editors[i].getModel() === model) {
                    return true;
                }
            }
        } catch (e) { }
        return false;
    };

    function getSchemaHoverDotNetHelper() {
        if (window.globalShortcuts && window.globalShortcuts.queryRunnerInstance) {
            return window.globalShortcuts.queryRunnerInstance;
        }
        return window.sqlDotNetHelper || null;
    }

    function escapeHoverHtml(text) {
        return String(text || '')
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;');
    }

    function cancelDwellTimer() {
        if (hoverState.dwellTimer) {
            clearTimeout(hoverState.dwellTimer);
            hoverState.dwellTimer = null;
        }
        hoverState.pendingKey = null;
    }

    function cancelHideTimer() {
        if (hoverState.hideTimer) {
            clearTimeout(hoverState.hideTimer);
            hoverState.hideTimer = null;
        }
    }

    function isHoverCardInputFocused() {
        return !!(hoverState.isVisible && hoverState.colSearchInputEl && typeof document !== 'undefined' && document.activeElement === hoverState.colSearchInputEl);
    }

    function updateColumnSearchClearVisibility() {
        if (!hoverState.colSearchClearBtnEl || !hoverState.colSearchInputEl) return;
        hoverState.colSearchClearBtnEl.style.display = hoverState.colSearchInputEl.value ? 'inline-flex' : 'none';
    }

    function hideHoverCardImmediate() {
        cancelDwellTimer();
        cancelHideTimer();
        hoverState.requestSeq++;
        hoverState.isVisible = false;
        hoverState.isPointerInside = false;
        hoverState.activeKey = null;
        hoverState.currentEditor = null;
        hoverState.currentAnchor = null;
        hoverState.currentData = null;
        hoverState.columnFilter = '';
        if (hoverState.colSearchInputEl) {
            hoverState.colSearchInputEl.value = '';
        }
        updateColumnSearchClearVisibility();
        if (hoverState.cardEl) {
            hoverState.cardEl.setAttribute('data-visible', 'false');
            hoverState.cardEl.style.display = 'none';
        }
    }

    function scheduleHideHoverCard(delayMs) {
        cancelHideTimer();
        hoverState.hideTimer = setTimeout(function () {
            if (isHoverCardInputFocused()) return;
            hideHoverCardImmediate();
        }, delayMs || 220);
    }

    function ensureHoverCardDom() {
        if (hoverState.cardEl) return hoverState.cardEl;
        if (typeof document === 'undefined' || !document.body) return null;

        var card = document.createElement('div');
        card.id = 'exploredb-schema-hover-card';
        card.className = 'schema-hover-card';
        card.setAttribute('data-visible', 'false');
        card.style.display = 'none';

        var header = document.createElement('div');
        header.className = 'schema-hover-header';

        var titleWrap = document.createElement('div');
        titleWrap.className = 'schema-hover-title-wrap';

        var badge = document.createElement('span');
        badge.className = 'schema-hover-badge';

        var nameSpan = document.createElement('span');
        nameSpan.className = 'schema-hover-name';

        titleWrap.appendChild(badge);
        titleWrap.appendChild(nameSpan);

        var actionsWrap = document.createElement('div');
        actionsWrap.className = 'schema-hover-actions';

        var copyBtn = document.createElement('button');
        copyBtn.type = 'button';
        copyBtn.className = 'schema-hover-copy-btn';
        copyBtn.innerHTML = '<i class="bi bi-copy"></i><span>Copy</span>';

        var expandBtn = document.createElement('button');
        expandBtn.type = 'button';
        expandBtn.className = 'schema-hover-copy-btn schema-hover-expand-btn';
        expandBtn.title = 'Expand to full popup';
        expandBtn.innerHTML = '<i class="bi bi-arrows-fullscreen"></i>';

        actionsWrap.appendChild(copyBtn);
        actionsWrap.appendChild(expandBtn);

        header.appendChild(titleWrap);
        header.appendChild(actionsWrap);

        var tabs = document.createElement('div');
        tabs.className = 'schema-hover-tabs';

        var colTabBtn = document.createElement('button');
        colTabBtn.type = 'button';
        colTabBtn.className = 'schema-hover-tab-btn';
        colTabBtn.textContent = 'Columns';

        var scriptTabBtn = document.createElement('button');
        scriptTabBtn.type = 'button';
        scriptTabBtn.className = 'schema-hover-tab-btn';
        scriptTabBtn.textContent = 'Definition';

        var colSearchWrap = document.createElement('div');
        colSearchWrap.className = 'schema-hover-col-search';
        colSearchWrap.style.display = 'none';

        var colSearchIcon = document.createElement('i');
        colSearchIcon.className = 'bi bi-search';

        var colSearchInput = document.createElement('input');
        colSearchInput.type = 'text';
        colSearchInput.className = 'schema-hover-col-search-input';
        colSearchInput.placeholder = 'Search column...';
        colSearchInput.setAttribute('aria-label', 'Search columns');

        var colSearchClearBtn = document.createElement('button');
        colSearchClearBtn.type = 'button';
        colSearchClearBtn.className = 'schema-hover-col-search-clear';
        colSearchClearBtn.title = 'Clear (Esc)';
        colSearchClearBtn.textContent = '\u00D7';
        colSearchClearBtn.style.display = 'none';

        colSearchWrap.appendChild(colSearchIcon);
        colSearchWrap.appendChild(colSearchInput);
        colSearchWrap.appendChild(colSearchClearBtn);

        tabs.appendChild(colTabBtn);
        tabs.appendChild(scriptTabBtn);
        tabs.appendChild(colSearchWrap);

        var body = document.createElement('div');
        body.className = 'schema-hover-body custom-scrollbar-light';

        card.appendChild(header);
        card.appendChild(tabs);
        card.appendChild(body);
        document.body.appendChild(card);

        card.addEventListener('mouseenter', function () {
            hoverState.isPointerInside = true;
            cancelHideTimer();
            cancelDwellTimer();
        });
        card.addEventListener('mouseleave', function () {
            hoverState.isPointerInside = false;
            if (isHoverCardInputFocused()) return;
            scheduleHideHoverCard(220);
        });
        card.addEventListener('mousedown', function (e) {
            e.stopPropagation();
        });

        colSearchInput.addEventListener('input', function () {
            hoverState.columnFilter = colSearchInput.value || '';
            updateColumnSearchClearVisibility();
            renderHoverColumnsTable(true);
        });

        colSearchInput.addEventListener('keydown', function (ev) {
            if (ev.key === 'Escape') {
                ev.preventDefault();
                ev.stopPropagation();
                if (colSearchInput.value) {
                    hoverState.columnFilter = '';
                    colSearchInput.value = '';
                    updateColumnSearchClearVisibility();
                    renderHoverColumnsTable(true);
                } else {
                    var edToFocus = hoverState.currentEditor;
                    hideHoverCardImmediate();
                    if (edToFocus && typeof edToFocus.focus === 'function') {
                        edToFocus.focus();
                    }
                }
            }
        });

        colSearchInput.addEventListener('blur', function () {
            setTimeout(function () {
                if (hoverState.isVisible && !hoverState.isPointerInside &&
                    (!hoverState.cardEl || !hoverState.cardEl.contains(document.activeElement))) {
                    scheduleHideHoverCard(140);
                }
            }, 80);
        });

        colSearchClearBtn.addEventListener('mousedown', function (e) {
            e.preventDefault();
            e.stopPropagation();
        });

        colSearchClearBtn.addEventListener('click', function () {
            hoverState.columnFilter = '';
            colSearchInput.value = '';
            updateColumnSearchClearVisibility();
            renderHoverColumnsTable(true);
            colSearchInput.focus();
        });

        colTabBtn.addEventListener('click', function () {
            if (!hoverState.currentData) return;
            hoverState.activeTab = 'columns';
            renderHoverCardContent();
        });

        scriptTabBtn.addEventListener('click', function () {
            if (!hoverState.currentData) return;
            hoverState.activeTab = 'script';
            renderHoverCardContent();
        });

        copyBtn.addEventListener('click', function () {
            copyCurrentHoverDefinition();
        });

        expandBtn.addEventListener('click', function () {
            var data = hoverState.currentData;
            if (!data || !data.fullName) return;
            var fullName = data.fullName;
            var tab = hoverState.activeTab || 'columns';
            var helper = getSchemaHoverDotNetHelper();
            hideHoverCardImmediate();
            if (helper) {
                helper.invokeMethodAsync('OpenExpandedSchemaHoverAsync', fullName, tab)
                    .catch(function () { });
            }
        });

        if (!hoverState.globalEscAttached && document.addEventListener) {
            hoverState.globalEscAttached = true;
            document.addEventListener('keydown', function (ev) {
                if (ev.key === 'Escape' && hoverState.isVisible) {
                    if (isHoverCardInputFocused() && hoverState.colSearchInputEl.value) {
                        return;
                    }
                    ev.stopPropagation();
                    hideHoverCardImmediate();
                }
            });
        }

        hoverState.cardEl = card;
        hoverState.headerBadgeEl = badge;
        hoverState.headerNameEl = nameSpan;
        hoverState.copyBtnEl = copyBtn;
        hoverState.tabsEl = tabs;
        hoverState.colTabBtnEl = colTabBtn;
        hoverState.scriptTabBtnEl = scriptTabBtn;
        hoverState.colSearchWrapEl = colSearchWrap;
        hoverState.colSearchInputEl = colSearchInput;
        hoverState.colSearchClearBtnEl = colSearchClearBtn;
        hoverState.bodyEl = body;
        return card;
    }

    function setCopyButtonFeedback(state) {
        var btn = hoverState.copyBtnEl;
        if (!btn) return;
        if (hoverState.copyResetTimer) {
            clearTimeout(hoverState.copyResetTimer);
            hoverState.copyResetTimer = null;
        }
        if (state === 'copying') {
            btn.disabled = true;
            btn.innerHTML = '<span class="spinner-border spinner-border-sm" style="width:11px;height:11px;"></span><span>Loading...</span>';
        } else if (state === 'copied') {
            btn.disabled = false;
            btn.innerHTML = '<i class="bi bi-check2 text-success"></i><span>Copied</span>';
            hoverState.copyResetTimer = setTimeout(function () {
                if (hoverState.copyBtnEl) {
                    hoverState.copyBtnEl.innerHTML = '<i class="bi bi-copy"></i><span>Copy</span>';
                }
                hoverState.copyResetTimer = null;
            }, 1600);
        } else if (state === 'failed') {
            btn.disabled = false;
            btn.innerHTML = '<i class="bi bi-x-circle text-danger"></i><span>Unavailable</span>';
            hoverState.copyResetTimer = setTimeout(function () {
                if (hoverState.copyBtnEl) {
                    hoverState.copyBtnEl.innerHTML = '<i class="bi bi-copy"></i><span>Copy</span>';
                }
                hoverState.copyResetTimer = null;
            }, 1800);
        } else {
            btn.disabled = false;
            btn.innerHTML = '<i class="bi bi-copy"></i><span>Copy</span>';
        }
    }

    async function writeTextToClipboardSafe(text) {
        var helper = getSchemaHoverDotNetHelper();
        if (helper) {
            try {
                var ok = await helper.invokeMethodAsync('SetClipboardTextAsync', text);
                if (ok) return true;
            } catch (e) { }
        }
        try {
            if (navigator.clipboard && navigator.clipboard.writeText) {
                await navigator.clipboard.writeText(text);
                return true;
            }
        } catch (e) { }
        return false;
    }

    async function copyCurrentHoverDefinition() {
        var data = hoverState.currentData;
        if (!data) return;

        var defText = data.definition;
        if (!data.isDefinitionLoaded) {
            setCopyButtonFeedback('copying');
            var helper = getSchemaHoverDotNetHelper();
            if (helper) {
                try {
                    defText = await helper.invokeMethodAsync('GetSchemaHoverDefinitionAsync', data.fullName);
                    if (hoverState.currentData === data) {
                        data.definition = defText;
                        data.isDefinitionLoaded = true;
                        if (hoverState.activeTab === 'script') {
                            renderHoverCardContent();
                        }
                    }
                } catch (e) {
                    defText = null;
                }
            }
        }

        if (!defText || !defText.trim()) {
            setCopyButtonFeedback('failed');
            return;
        }

        var copied = await writeTextToClipboardSafe(defText);
        setCopyButtonFeedback(copied ? 'copied' : 'failed');
    }

    function renderScriptElement(defText) {
        var body = hoverState.bodyEl;
        if (!body) return;

        if (!defText || !defText.trim()) {
            body.innerHTML = '<div class="schema-hover-status"><i class="bi bi-lock"></i><span>Definition unavailable (object may be encrypted or lack VIEW DEFINITION permission).</span></div>';
            return;
        }

        var isLight = typeof document !== 'undefined' && document.documentElement && document.documentElement.getAttribute('data-bs-theme') === 'light';
        var themeClass = isLight ? 'vs' : 'vs-dark';

        var pre = document.createElement('pre');
        pre.className = 'schema-hover-code monaco-editor ' + themeClass;
        pre.textContent = defText;
        body.innerHTML = '';
        body.appendChild(pre);

        if (defText.length <= 25000 && typeof monaco !== 'undefined' && monaco.editor && typeof monaco.editor.colorize === 'function') {
            var expectedData = hoverState.currentData;
            var expectedSeq = hoverState.requestSeq;
            monaco.editor.colorize(defText, 'sql', { tabSize: 4 }).then(function (html) {
                if (!hoverState.isVisible || hoverState.currentData !== expectedData || hoverState.activeTab !== 'script' || hoverState.requestSeq !== expectedSeq) {
                    return;
                }
                if (body.contains(pre)) {
                    pre.innerHTML = html;
                }
            }).catch(function () { });
        }
    }

    function loadDefinitionForActiveCard() {
        var data = hoverState.currentData;
        var body = hoverState.bodyEl;
        if (!data || !body) return;

        if (data.isDefinitionLoaded) {
            renderScriptElement(data.definition);
            return;
        }

        var isTargetTable = (data.kind === 'Table') || (data.kind === 'Synonym' && data.targetKind === 'Table');
        var label = isTargetTable ? 'Generating DDL script...' : 'Loading definition...';
        body.innerHTML = '<div class="schema-hover-status"><span class="spinner-border spinner-border-sm text-primary"></span><span>' + escapeHoverHtml(label) + '</span></div>';

        var helper = getSchemaHoverDotNetHelper();
        if (!helper) {
            body.innerHTML = '<div class="schema-hover-status"><span>Unable to reach schema service.</span></div>';
            return;
        }

        var expectedData = data;
        var expectedSeq = hoverState.requestSeq;
        helper.invokeMethodAsync('GetSchemaHoverDefinitionAsync', data.fullName)
            .then(function (def) {
                expectedData.definition = def;
                expectedData.isDefinitionLoaded = true;
                if (!hoverState.isVisible || hoverState.currentData !== expectedData || hoverState.activeTab !== 'script' || hoverState.requestSeq !== expectedSeq) {
                    return;
                }
                updateCopyButtonVisibility();
                renderScriptElement(def);
                repositionHoverCard();
            })
            .catch(function () {
                if (!hoverState.isVisible || hoverState.currentData !== expectedData || hoverState.activeTab !== 'script') {
                    return;
                }
                updateCopyButtonVisibility();
                body.innerHTML = '<div class="schema-hover-status"><i class="bi bi-exclamation-triangle text-warning"></i><span>Error loading script.</span></div>';
            });
    }

    function isHoverColumnsCapable(data) {
        if (!data) return false;
        if (data.kind === 'Table' || data.kind === 'View') return true;
        return data.kind === 'Synonym' && (data.targetKind === 'Table' || data.targetKind === 'View');
    }

    function formatHoverHeaderTitle(data) {
        if (!data || !data.fullName) return '';
        if (data.targetFullName) {
            return data.targetKind
                ? (data.fullName + ' \u2192 ' + data.targetFullName + ' (' + data.targetKind + ')')
                : (data.fullName + ' \u2192 ' + data.targetFullName);
        }
        return data.fullName;
    }

    function updateCopyButtonVisibility() {
        var btn = hoverState.copyBtnEl;
        var data = hoverState.currentData;
        if (!btn || !data) return;

        var isTableOrView = isHoverColumnsCapable(data);
        var isViewingDefinition = !isTableOrView || hoverState.activeTab === 'script';
        var hasDefinition = !!(data.isDefinitionLoaded && data.definition && data.definition.trim());
        btn.style.display = (isViewingDefinition && hasDefinition) ? 'inline-flex' : 'none';
    }

    function renderHoverColumnsTable(skipReposition) {
        var data = hoverState.currentData;
        var body = hoverState.bodyEl;
        if (!data || !body) return;

        var cols = data.columns || [];
        var rawFilter = (hoverState.columnFilter || '').trim();
        var lowerFilter = rawFilter.toLowerCase();

        var filtered = [];
        for (var i = 0; i < cols.length; i++) {
            var c = cols[i];
            var cName = c.name !== undefined ? c.name : c.Name;
            if (!lowerFilter || String(cName || '').toLowerCase().indexOf(lowerFilter) !== -1) {
                filtered.push(c);
            }
        }

        if (hoverState.colTabBtnEl) {
            hoverState.colTabBtnEl.textContent = lowerFilter
                ? ('Columns (' + filtered.length + '/' + cols.length + ')')
                : ('Columns (' + cols.length + ')');
        }

        if (hoverState.colSearchWrapEl) {
            hoverState.colSearchWrapEl.style.display = cols.length > 0 ? 'flex' : 'none';
        }

        if (cols.length === 0) {
            body.innerHTML = '<div class="schema-hover-status"><span>No column metadata loaded.</span></div>';
        } else if (filtered.length === 0) {
            body.innerHTML = '<div class="schema-hover-status"><span>No columns matching "' + escapeHoverHtml(rawFilter) + '".</span></div>';
        } else {
            var rowsHtml = '';
            for (var j = 0; j < filtered.length; j++) {
                var fc = filtered[j];
                var fcName = fc.name !== undefined ? fc.name : fc.Name;
                var fcType = fc.dataType !== undefined ? fc.dataType : fc.DataType;
                rowsHtml += '<tr><td>' + escapeHoverHtml(fcName) + '</td><td>' + escapeHoverHtml(fcType) + '</td></tr>';
            }
            body.innerHTML = '<table class="schema-hover-table"><thead><tr><th>Column</th><th>Data Type</th></tr></thead><tbody>' + rowsHtml + '</tbody></table>';
        }
        body.scrollTop = 0;

        if (!skipReposition) {
            repositionHoverCard();
        }
    }

    function renderHoverCardContent() {
        var data = hoverState.currentData;
        var body = hoverState.bodyEl;
        if (!data || !body) return;

        var isTableOrView = isHoverColumnsCapable(data);
        hoverState.tabsEl.style.display = isTableOrView ? 'flex' : 'none';

        if (isTableOrView) {
            hoverState.colTabBtnEl.className = 'schema-hover-tab-btn' + (hoverState.activeTab === 'columns' ? ' active' : '');
            hoverState.scriptTabBtnEl.className = 'schema-hover-tab-btn' + (hoverState.activeTab === 'script' ? ' active' : '');
            hoverState.colTabBtnEl.textContent = 'Columns (' + (data.columns ? data.columns.length : 0) + ')';
            hoverState.scriptTabBtnEl.textContent = 'Definition';
        } else {
            hoverState.activeTab = 'script';
        }
        hoverState.copyBtnEl.title = 'Copy Definition';
        updateCopyButtonVisibility();

        if (isTableOrView && hoverState.activeTab === 'columns') {
            renderHoverColumnsTable(false);
            return;
        }

        if (hoverState.colSearchWrapEl) {
            hoverState.colSearchWrapEl.style.display = 'none';
        }

        loadDefinitionForActiveCard();
        repositionHoverCard();
    }

    function repositionHoverCard() {
        var card = hoverState.cardEl;
        var editor = hoverState.currentEditor;
        var anchor = hoverState.currentAnchor;
        if (!card || !editor || !anchor || !hoverState.isVisible) return;

        try {
            var editorDom = editor.getDomNode();
            if (!editorDom) return;

            var vis = editor.getScrolledVisiblePosition({
                lineNumber: anchor.lineNumber,
                column: anchor.startColumn
            });
            if (!vis) return;

            var editorRect = editorDom.getBoundingClientRect();
            var anchorX = editorRect.left + vis.left;
            var anchorBottom = editorRect.top + vis.top + vis.height;
            var anchorTop = editorRect.top + vis.top;

            card.style.display = 'flex';
            var rect = card.getBoundingClientRect();
            var vw = window.innerWidth;
            var vh = window.innerHeight;
            var margin = 12;

            var left = Math.max(margin, Math.min(anchorX, vw - rect.width - margin));
            var top = anchorBottom + 3;
            if (top + rect.height > vh - margin) {
                var aboveTop = anchorTop - rect.height - 3;
                if (aboveTop >= margin) {
                    top = aboveTop;
                } else {
                    top = Math.max(margin, vh - rect.height - margin);
                }
            }

            card.style.left = Math.round(left) + 'px';
            card.style.top = Math.round(top) + 'px';
        } catch (e) { }
    }

    function normalizeHoverPayload(raw) {
        if (!raw) return null;
        return {
            kind: raw.kind || raw.Kind || '',
            fullName: raw.fullName || raw.FullName || '',
            columns: raw.columns || raw.Columns || [],
            isDefinitionLoaded: !!(raw.isDefinitionLoaded !== undefined ? raw.isDefinitionLoaded : raw.IsDefinitionLoaded),
            definition: raw.definition !== undefined ? raw.definition : raw.Definition,
            targetFullName: raw.targetFullName || raw.TargetFullName || null,
            targetKind: raw.targetKind || raw.TargetKind || null
        };
    }

    function showHoverCardForToken(editor, anchor, data, key) {
        var card = ensureHoverCardDom();
        if (!card) return;

        cancelHideTimer();
        hoverState.isVisible = true;
        hoverState.activeKey = key;
        hoverState.currentEditor = editor;
        hoverState.currentAnchor = anchor;
        hoverState.currentData = data;
        hoverState.activeTab = isHoverColumnsCapable(data) ? 'columns' : 'script';
        hoverState.columnFilter = '';
        if (hoverState.colSearchInputEl) {
            hoverState.colSearchInputEl.value = '';
        }
        updateColumnSearchClearVisibility();
        card.setAttribute('data-visible', 'true');

        var badgeText = data.kind === 'Procedure'
            ? 'SP'
            : (data.kind === 'Function'
                ? 'FUNC'
                : (data.kind === 'Synonym' ? 'SYN' : data.kind.toUpperCase()));
        var headerTitle = formatHoverHeaderTitle(data);
        hoverState.headerBadgeEl.textContent = badgeText;
        hoverState.headerBadgeEl.className = 'schema-hover-badge kind-' + data.kind.toLowerCase();
        hoverState.headerNameEl.textContent = headerTitle;
        hoverState.headerNameEl.title = headerTitle;
        setCopyButtonFeedback('reset');

        renderHoverCardContent();
    }

    function extractObjectTokenAtPosition(model, position) {
        if (!model || !position) return null;
        var lineNum = position.lineNumber;
        var col = position.column;
        if (col > 10000) return null;

        var winStartCol = Math.max(1, col - 200);
        var slice = model.getValueInRange({
            startLineNumber: lineNum,
            startColumn: winStartCol,
            endLineNumber: lineNum,
            endColumn: col + 200
        });
        if (!slice) return null;

        var rel = col - winStartCol;
        if (rel < 0 || rel > slice.length) return null;

        var isObjChar = function (ch) {
            return (ch >= 'a' && ch <= 'z') ||
                (ch >= 'A' && ch <= 'Z') ||
                (ch >= '0' && ch <= '9') ||
                ch === '_' || ch === '.' || ch === '[' || ch === ']';
        };

        if (rel === slice.length || !isObjChar(slice[rel])) {
            if (rel > 0 && isObjChar(slice[rel - 1])) {
                rel--;
            } else {
                return null;
            }
        }

        var s = rel;
        while (s > 0 && isObjChar(slice[s - 1])) s--;
        var e = rel + 1;
        while (e < slice.length && isObjChar(slice[e])) e++;

        while (s < e && slice[s] === '.') s++;
        while (e > s && slice[e - 1] === '.') e--;
        if (e <= s) return null;

        var objectName = slice.substring(s, e);
        if (!objectName || /^\d+$/.test(objectName)) return null;

        var lowerClean = objectName.replace(/[\[\]]/g, '').toLowerCase();
        if (skippedHoverWords.has(lowerClean)) return null;

        return {
            objectName: objectName,
            lineNumber: lineNum,
            startColumn: winStartCol + s,
            endColumn: winStartCol + e
        };
    }

    window.attachSchemaHoverPopup = function (editor) {
        if (!editor || !isMainQueryEditor(editor)) return;
        if (editor.__schemaHoverAttached) return;
        editor.__schemaHoverAttached = true;

        editor.onMouseMove(function (e) {
            try {
                if (isHoverCardInputFocused()) {
                    cancelDwellTimer();
                    cancelHideTimer();
                    return;
                }
                if (!e || !e.target || e.target.type !== 6 || !e.target.position) {
                    cancelDwellTimer();
                    if (hoverState.isVisible && hoverState.currentEditor === editor) {
                        scheduleHideHoverCard(220);
                    }
                    return;
                }

                var domNode = editor.getDomNode();
                if (domNode && domNode.querySelector('.suggest-widget.visible')) {
                    cancelDwellTimer();
                    if (hoverState.isVisible) hideHoverCardImmediate();
                    return;
                }

                var model = editor.getModel();
                if (!model || model.getLanguageId() !== 'sql') return;

                var tok = extractObjectTokenAtPosition(model, e.target.position);
                if (!tok) {
                    cancelDwellTimer();
                    if (hoverState.isVisible && hoverState.currentEditor === editor) {
                        scheduleHideHoverCard(220);
                    }
                    return;
                }

                var key = editor.getId() + '::' + tok.lineNumber + '::' + tok.startColumn + '::' + tok.endColumn + '::' + tok.objectName;
                if (hoverState.isVisible && hoverState.activeKey === key) {
                    cancelHideTimer();
                    cancelDwellTimer();
                    return;
                }

                if (hoverState.dwellTimer && hoverState.pendingKey === key) {
                    cancelHideTimer();
                    return;
                }

                cancelHideTimer();
                cancelDwellTimer();
                hoverState.pendingKey = key;
                hoverState.dwellTimer = setTimeout(function () {
                    hoverState.dwellTimer = null;
                    hoverState.pendingKey = null;
                    var helper = getSchemaHoverDotNetHelper();
                    if (!helper) return;

                    var mySeq = ++hoverState.requestSeq;
                    helper.invokeMethodAsync('GetSchemaHoverObject', tok.objectName)
                        .then(function (raw) {
                            if (mySeq !== hoverState.requestSeq) return;
                            var data = normalizeHoverPayload(raw);
                            if (!data || !data.kind) {
                                if (hoverState.isVisible) hideHoverCardImmediate();
                                return;
                            }
                            showHoverCardForToken(editor, tok, data, key);
                        })
                        .catch(function () { });
                }, 380);
            } catch (err) { }
        });

        editor.onMouseLeave(function () {
            cancelDwellTimer();
            if (hoverState.isVisible && hoverState.currentEditor === editor && !isHoverCardInputFocused()) {
                scheduleHideHoverCard(220);
            }
        });

        editor.onMouseDown(function () {
            hideHoverCardImmediate();
        });

        editor.onDidScrollChange(function () {
            if (hoverState.isVisible && hoverState.currentEditor === editor) {
                hideHoverCardImmediate();
            }
        });

        editor.onDidChangeModelContent(function () {
            if (hoverState.isVisible && hoverState.currentEditor === editor) {
                hideHoverCardImmediate();
            }
        });

        if (typeof editor.onDidChangeModel === 'function') {
            editor.onDidChangeModel(function () {
                if (hoverState.isVisible && hoverState.currentEditor === editor) {
                    hideHoverCardImmediate();
                }
            });
        }

        editor.onDidDispose(function () {
            if (hoverState.currentEditor === editor) {
                hideHoverCardImmediate();
            }
        });
    };
})();




















window.createBlobUrlFromStream = async function(contentStreamReference, mimeType) {
    const arrayBuffer = await contentStreamReference.arrayBuffer();
    const blob = new Blob([arrayBuffer], { type: mimeType || 'application/pdf' });
    return URL.createObjectURL(blob);
};

window.revokeBlobUrl = function(url) {
    if (url && url.startsWith('blob:')) {
        URL.revokeObjectURL(url);
    }
};

window.sqlDiffNavigator = null;

function getDiffEditorInstance(editorId) {
    editorId = editorId || "sql-diff-editor";

    // 1. Check window.blazorMonaco registry
    if (window.blazorMonaco && typeof window.blazorMonaco.getEditor === 'function') {
        var ed = window.blazorMonaco.getEditor(editorId, true);
        if (ed && typeof ed.getLineChanges === 'function') {
            return ed;
        }
        var edNormal = window.blazorMonaco.getEditor(editorId);
        if (edNormal && typeof edNormal.getLineChanges === 'function') {
            return edNormal;
        }
    }

    // 2. Check window.blazorMonaco.editors array directly
    if (window.blazorMonaco && Array.isArray(window.blazorMonaco.editors)) {
        var holder = window.blazorMonaco.editors.find(function (h) {
            return h.id === editorId;
        });
        if (holder && holder.editor && typeof holder.editor.getLineChanges === 'function') {
            return holder.editor;
        }
    }

    return null;
}

window.initSqlDiffNavigator = function (editorId) {
    return true;
};

window.sqlDiffNavigateBlock = function (editorId, direction) {
    editorId = editorId || "sql-diff-editor";
    var diffEditor = getDiffEditorInstance(editorId);
    if (!diffEditor) return false;

    var changes = diffEditor.getLineChanges();
    if (!changes || changes.length === 0) return false;

    var origEditor = diffEditor.getOriginalEditor();
    var modEditor = diffEditor.getModifiedEditor();
    var isOrigFocused = origEditor && typeof origEditor.hasTextFocus === 'function' && origEditor.hasTextFocus();
    var activeEditor = isOrigFocused ? origEditor : modEditor;
    if (!activeEditor) return false;

    var currentPos = (typeof activeEditor.getPosition === 'function' && activeEditor.getPosition()) || { lineNumber: 1, column: 1 };
    var currentLine = currentPos.lineNumber;

    // Helper to get line bounds for a change on the relevant side (DiffMate pattern)
    function getChangeRange(c) {
        if (isOrigFocused) {
            var start = c.originalStartLineNumber > 0 ? c.originalStartLineNumber : (c.originalEndLineNumber > 0 ? c.originalEndLineNumber : 1);
            var end = c.originalEndLineNumber > 0 ? c.originalEndLineNumber : start;
            return { start: start, end: end };
        } else {
            var start = c.modifiedStartLineNumber > 0 ? c.modifiedStartLineNumber : (c.modifiedEndLineNumber > 0 ? c.modifiedEndLineNumber : 1);
            var end = c.modifiedEndLineNumber > 0 ? c.modifiedEndLineNumber : start;
            return { start: start, end: end };
        }
    }

    // Check if cursor is currently within any diff chunk
    var currentDiffIdx = -1;
    for (var i = 0; i < changes.length; i++) {
        var range = getChangeRange(changes[i]);
        if (currentLine >= range.start && currentLine <= range.end) {
            currentDiffIdx = i;
            break;
        }
    }

    var targetChange = null;

    if (direction === 'next' || direction === 1) {
        if (currentDiffIdx !== -1) {
            targetChange = changes[(currentDiffIdx + 1) % changes.length];
        } else {
            for (var i = 0; i < changes.length; i++) {
                var range = getChangeRange(changes[i]);
                if (range.start > currentLine) {
                    targetChange = changes[i];
                    break;
                }
            }
            if (!targetChange) targetChange = changes[0]; // Wrap around
        }
    } else {
        if (currentDiffIdx !== -1) {
            targetChange = changes[(currentDiffIdx - 1 + changes.length) % changes.length];
        } else {
            for (var i = changes.length - 1; i >= 0; i--) {
                var range = getChangeRange(changes[i]);
                if (range.end < currentLine) {
                    targetChange = changes[i];
                    break;
                }
            }
            if (!targetChange) targetChange = changes[changes.length - 1]; // Wrap around
        }
    }

    if (!targetChange) return false;

    // Prefer jumping to modified side's line. If pure deletion on modified, jump to original side.
    var targetEditor = targetChange.modifiedStartLineNumber > 0 ? modEditor : origEditor;
    var targetLine = targetChange.modifiedStartLineNumber > 0 ? targetChange.modifiedStartLineNumber : targetChange.originalStartLineNumber;

    if (targetEditor) {
        var line = targetLine > 0 ? targetLine : 1;
        targetEditor.revealLineInCenter(line);
        targetEditor.setPosition({ lineNumber: line, column: 1 });
        targetEditor.focus();
        return true;
    }
    return false;
};

window.sqlDiffNext = function (editorId) {
    return window.sqlDiffNavigateBlock(editorId, 'next');
};

window.sqlDiffPrev = function (editorId) {
    return window.sqlDiffNavigateBlock(editorId, 'prev');
};

window.sqlDiffSetSideBySide = function (editorId, sideBySide) {
    var diffEditor = getDiffEditorInstance(editorId);
    if (!diffEditor) return false;
    diffEditor.updateOptions({ renderSideBySide: sideBySide });
    return true;
};

window.initSqlCompareSplitter = function (dotNetRef) {
    // 1. Top Panel Resizer (between Object List and Diff Viewer)
    var topSplitter = document.getElementById('sql-compare-splitter');
    var topPanel = document.getElementById('sql-compare-top-panel');
    
    if (topSplitter && topPanel && !topSplitter._hasSplitterHandler) {
        topSplitter._hasSplitterHandler = true;
        topSplitter.addEventListener('pointerdown', function (e) {
            e.preventDefault();
            try { topSplitter.setPointerCapture(e.pointerId); } catch (err) {}

            var startY = e.clientY;
            var startHeight = topPanel.offsetHeight;
            var minHeight = 120;
            var lastHeight = startHeight;
        var layoutRaf = null;

            topSplitter.classList.add('dragging');
            document.body.style.cursor = 'row-resize';
            document.body.style.userSelect = 'none';

            function onPointerMove(moveEvent) {
                var deltaY = moveEvent.clientY - startY;
                var newHeight = Math.round(Math.max(minHeight, startHeight + deltaY));
                lastHeight = newHeight;
                topPanel.style.height = newHeight + 'px';
                topPanel.style.maxHeight = 'none';
                window.dispatchEvent(new Event('resize'));
            }

            function onPointerUp(upEvent) {
            if (layoutRaf) {
                cancelAnimationFrame(layoutRaf);
                layoutRaf = null;
            }
                try { topSplitter.releasePointerCapture(upEvent.pointerId); } catch (err) {}
                topSplitter.removeEventListener('pointermove', onPointerMove);
                topSplitter.removeEventListener('pointerup', onPointerUp);
                topSplitter.removeEventListener('pointercancel', onPointerUp);
                topSplitter.classList.remove('dragging');
                document.body.style.cursor = '';
                document.body.style.userSelect = '';
                window.dispatchEvent(new Event('resize'));

                if (dotNetRef && typeof dotNetRef.invokeMethodAsync === 'function') {
                    if (window.layoutMonacoEditors) {
                    window.layoutMonacoEditors();
                }
                dotNetRef.invokeMethodAsync('SetTopPanelHeight', lastHeight);
                }
            }

            topSplitter.addEventListener('pointermove', onPointerMove);
            topSplitter.addEventListener('pointerup', onPointerUp);
            topSplitter.addEventListener('pointercancel', onPointerUp);
        });
    }

    // 2. Diff Panel Resizer (at bottom of Diff Viewer)
    var diffSplitter = document.getElementById('sql-compare-diff-resizer');
    var diffPanel = document.getElementById('sql-compare-diff-panel');

    if (diffSplitter && diffPanel && !diffSplitter._hasSplitterHandler) {
        diffSplitter._hasSplitterHandler = true;
        diffSplitter.addEventListener('pointerdown', function (e) {
            e.preventDefault();
            try { diffSplitter.setPointerCapture(e.pointerId); } catch (err) {}

            var startY = e.clientY;
            var startHeight = diffPanel.offsetHeight;
            var minHeight = 220;
            var lastHeight = startHeight;
        var layoutRaf = null;

            diffSplitter.classList.add('dragging');
            document.body.style.cursor = 'row-resize';
            document.body.style.userSelect = 'none';

            function onPointerMove(moveEvent) {
                var deltaY = moveEvent.clientY - startY;
                var newHeight = Math.round(Math.max(minHeight, startHeight + deltaY));
                lastHeight = newHeight;
                diffPanel.style.height = newHeight + 'px';
                if (!layoutRaf) {
                    layoutRaf = requestAnimationFrame(function () {
                        layoutRaf = null;
                        if (window.layoutMonacoEditors) {
                            window.layoutMonacoEditors();
                        }
                    });
                }
                window.dispatchEvent(new Event('resize'));
            }

            function onPointerUp(upEvent) {
            if (layoutRaf) {
                cancelAnimationFrame(layoutRaf);
                layoutRaf = null;
            }
                try { diffSplitter.releasePointerCapture(upEvent.pointerId); } catch (err) {}
                diffSplitter.removeEventListener('pointermove', onPointerMove);
                diffSplitter.removeEventListener('pointerup', onPointerUp);
                diffSplitter.removeEventListener('pointercancel', onPointerUp);
                diffSplitter.classList.remove('dragging');
                document.body.style.cursor = '';
                document.body.style.userSelect = '';
                window.dispatchEvent(new Event('resize'));

                if (dotNetRef && typeof dotNetRef.invokeMethodAsync === 'function') {
                    if (window.layoutMonacoEditors) {
                    window.layoutMonacoEditors();
                }
                dotNetRef.invokeMethodAsync('SetDiffPanelHeight', lastHeight);
                }
            }

            diffSplitter.addEventListener('pointermove', onPointerMove);
            diffSplitter.addEventListener('pointerup', onPointerUp);
            diffSplitter.addEventListener('pointercancel', onPointerUp);
        });
    }

    return true;
};

window.layoutMonacoEditors = function () {
    if (typeof monaco !== 'undefined' && monaco.editor) {
        if (typeof monaco.editor.getEditors === 'function') {
            var editors = monaco.editor.getEditors();
            for (var i = 0; i < editors.length; i++) {
                try { editors[i].layout(); } catch (err) {}
            }
        }
        if (typeof monaco.editor.getDiffEditors === 'function') {
            var diffEditors = monaco.editor.getDiffEditors();
            for (var j = 0; j < diffEditors.length; j++) {
                try { diffEditors[j].layout(); } catch (err) {}
            }
        }
    }
};

window.addEventListener('resize', function () {
    if (window.layoutMonacoEditors) {
        window.layoutMonacoEditors();
    }
}, { passive: true });

window.initQueryEditorSplitter = function (dotNetRef, splitterId, wrapperId) {
    splitterId = splitterId || 'query-editor-resizer';
    wrapperId = wrapperId || 'query-editor-wrapper';
    var splitter = document.getElementById(splitterId);
    var wrapper = document.getElementById(wrapperId);
    if (!splitter || !wrapper) return false;

    if (window.ResizeObserver && !wrapper._hasResizeObserver) {
        wrapper._hasResizeObserver = true;
        var ro = new ResizeObserver(function () {
            if (window.layoutMonacoEditors) {
                window.layoutMonacoEditors();
            }
        });
        ro.observe(wrapper);
    }

    if (splitter._hasSplitterHandler) return true;
    splitter._hasSplitterHandler = true;

    splitter.addEventListener('pointerdown', function (e) {
        e.preventDefault();
        try { splitter.setPointerCapture(e.pointerId); } catch (err) {}

        var startY = e.clientY;
        var startHeight = wrapper.offsetHeight;
        var minHeight = 120;
        var lastHeight = startHeight;
        var layoutRaf = null;

        splitter.classList.add('dragging');
        document.body.style.cursor = 'row-resize';
        document.body.style.userSelect = 'none';

        var workspace = wrapper.closest('.query-runner-workspace') || document.querySelector('.query-runner-workspace');
        var maxAllowed = workspace ? Math.max(minHeight, workspace.offsetHeight - 120) : (window.innerHeight - 250);

        function onPointerMove(moveEvent) {
            var deltaY = moveEvent.clientY - startY;
            var newHeight = Math.round(Math.min(maxAllowed, Math.max(minHeight, startHeight + deltaY)));
            lastHeight = newHeight;
            wrapper.style.height = newHeight + 'px';
            wrapper.style.flexGrow = '0';

            if (!layoutRaf) {
                layoutRaf = requestAnimationFrame(function () {
                    layoutRaf = null;
                    if (window.layoutMonacoEditors) {
                        window.layoutMonacoEditors();
                    }
                });
            }
            window.dispatchEvent(new Event('resize'));
        }

        function onPointerUp(upEvent) {
            if (layoutRaf) {
                cancelAnimationFrame(layoutRaf);
                layoutRaf = null;
            }
            try { splitter.releasePointerCapture(upEvent.pointerId); } catch (err) {}
            splitter.removeEventListener('pointermove', onPointerMove);
            splitter.removeEventListener('pointerup', onPointerUp);
            splitter.removeEventListener('pointercancel', onPointerUp);
            splitter.classList.remove('dragging');
            document.body.style.cursor = '';
            document.body.style.userSelect = '';
            window.dispatchEvent(new Event('resize'));

            if (dotNetRef && typeof dotNetRef.invokeMethodAsync === 'function') {
                if (window.layoutMonacoEditors) {
                    window.layoutMonacoEditors();
                }
                dotNetRef.invokeMethodAsync('SetQueryEditorHeight', lastHeight);
            }
        }

        splitter.addEventListener('pointermove', onPointerMove);
        splitter.addEventListener('pointerup', onPointerUp);
        splitter.addEventListener('pointercancel', onPointerUp);
    });

    return true;
};

window.initGridColumnResizers = function (containerId, dotNetRef) {
    var container = document.getElementById(containerId);
    if (!container) return false;

    if (container._hasGridResizer) {
        container._dotNetRef = dotNetRef;
        return true;
    }
    container._hasGridResizer = true;
    container._dotNetRef = dotNetRef;

    var table = container.querySelector('.result-set-table');
    var guide = container.querySelector('.grid-col-guide');
    var dropIndicator = container.querySelector('.grid-col-drop-indicator');
    if (!table) return false;

    var isDragging = false;
    var hasMoved = false;
    var hasCaptured = false;
    var isAutoFitting = false;
    var startX = 0;
    var startWidth = 0;
    var currentTh = null;
    var currentColName = null;
    var currentPointerId = null;

    var measureCanvas = document.createElement('canvas');
    var measureCtx = measureCanvas.getContext('2d');

    var isReorderCandidate = false;
    var isReordering = false;
    var reorderStartX = 0;
    var reorderTh = null;
    var reorderFromVisualIdx = -1;
    var reorderDropSlot = -1;

    function getReorderableThs() {
        return Array.prototype.slice.call(table.querySelectorAll('thead th.col-reorderable'));
    }

    function suppressNextClick() {
        var blockClick = function (evt) {
            evt.stopPropagation();
            evt.preventDefault();
            window.removeEventListener('click', blockClick, true);
        };
        window.addEventListener('click', blockClick, true);
        setTimeout(function () {
            window.removeEventListener('click', blockClick, true);
        }, 120);
    }

    function getColumnFromEvent(e) {
        // 1. Direct handle in <th>
        if (e.target && e.target.classList && e.target.classList.contains('grid-col-resizer')) {
            var th = e.target.closest('th');
            if (!th) return null;
            return {
                th: th,
                colIndex: parseInt(th.getAttribute('data-col-index'), 10),
                colName: th.getAttribute('data-col-name'),
                fromHandle: true
            };
        }

        // 2. Cell edge detection (works on any <th> or <td> across both header and data rows)
        var cell = e.target ? e.target.closest('th, td') : null;
        if (!cell) return null;

        var rect = cell.getBoundingClientRect();
        var edgeThreshold = 6;
        var isRightEdge = (e.clientX >= rect.right - edgeThreshold && e.clientX <= rect.right + 3);
        var isLeftEdge = (e.clientX >= rect.left - 3 && e.clientX <= rect.left + edgeThreshold);

        if (!isRightEdge && !isLeftEdge) return null;

        var targetCell = isRightEdge ? cell : cell.previousElementSibling;
        if (!targetCell) return null;
        if (targetCell.classList.contains('col-index')) return null;

        var cellIdx = targetCell.cellIndex;
        if (cellIdx < 1) return null;

        var thead = table.querySelector('thead');
        if (!thead) return null;
        var allThs = thead.querySelectorAll('th');
        var th = allThs[cellIdx];
        if (!th || th.classList.contains('col-index')) return null;

        return {
            th: th,
            colIndex: parseInt(th.getAttribute('data-col-index'), 10),
            colName: th.getAttribute('data-col-name'),
            fromHandle: false,
            cell: targetCell
        };
    }

    function updateReorderDropIndicator(clientX) {
        var dataThs = getReorderableThs();
        if (dataThs.length === 0) return;

        var cRect = container.getBoundingClientRect();
        if (clientX > cRect.right - 35) {
            container.scrollLeft += 10;
        } else if (clientX < cRect.left + 35) {
            container.scrollLeft -= 10;
        }

        var slot = dataThs.length;
        var indicatorClientX = 0;
        for (var i = 0; i < dataThs.length; i++) {
            var r = dataThs[i].getBoundingClientRect();
            var mid = r.left + r.width / 2;
            if (clientX < mid) {
                slot = i;
                indicatorClientX = r.left;
                break;
            }
        }
        if (slot === dataThs.length) {
            indicatorClientX = dataThs[dataThs.length - 1].getBoundingClientRect().right;
        }
        reorderDropSlot = slot;

        if (dropIndicator) {
            var dropX = indicatorClientX - cRect.left + container.scrollLeft;
            var scrollTop = container.scrollTop || 0;
            var visibleHeight = Math.max(28, Math.min(table.offsetHeight - scrollTop, container.clientHeight || table.offsetHeight));
            dropIndicator.style.left = Math.max(0, Math.round(dropX) - 1) + 'px';
            dropIndicator.style.top = Math.round(scrollTop) + 'px';
            dropIndicator.style.height = Math.round(visibleHeight) + 'px';
            dropIndicator.style.display = 'block';
        }
    }

    function attachWindowDragListeners() {
        window.addEventListener('pointermove', onPointerMove);
        window.addEventListener('pointerup', onPointerUp);
        window.addEventListener('pointercancel', onPointerUp);
    }

    function detachWindowDragListeners() {
        window.removeEventListener('pointermove', onPointerMove);
        window.removeEventListener('pointerup', onPointerUp);
        window.removeEventListener('pointercancel', onPointerUp);
    }

    function onPointerMove(e) {
        if (isReorderCandidate) {
            if (!isReordering) {
                if (Math.abs(e.clientX - reorderStartX) <= 5) return;
                isReordering = true;
                container.classList.remove('grid-col-hover');
                document.body.classList.add('grid-col-reordering');
                if (reorderTh) reorderTh.classList.add('dragging-col-header');
                try { container.setPointerCapture(e.pointerId); } catch (err) {}
            }
            updateReorderDropIndicator(e.clientX);
            return;
        }

        if (!isDragging) {
            var colInfo = getColumnFromEvent(e);
            if (colInfo) {
                container.classList.add('grid-col-hover');
            } else {
                container.classList.remove('grid-col-hover');
            }
            return;
        }

        if (e._gridResizeHandled) return;
        e._gridResizeHandled = true;

        var deltaX = e.clientX - startX;
        if (!hasMoved) {
            if (Math.abs(deltaX) <= 2) {
                return;
            }
            hasMoved = true;
            // Capture only after real drag movement so clicks/dblclick still target the border element.
            if (!hasCaptured && currentPointerId !== null) {
                try {
                    container.setPointerCapture(currentPointerId);
                    hasCaptured = true;
                } catch (err) {}
            }
            if (guide && currentTh) {
                var cRectInit = container.getBoundingClientRect();
                var thRectInit = currentTh.getBoundingClientRect();
                var guideXInit = thRectInit.right - cRectInit.left + container.scrollLeft;
                guide.style.left = Math.round(guideXInit) + 'px';
                guide.style.top = '0px';
                guide.style.height = table.offsetHeight + 'px';
                guide.style.display = 'block';
            }
        }

        var minWidth = 50;
        var newWidth = Math.max(minWidth, Math.round(startWidth + deltaX));

        currentTh.style.width = newWidth + 'px';
        currentTh.style.minWidth = newWidth + 'px';
        currentTh.style.maxWidth = Math.max(newWidth, 1200) + 'px';

        // Auto-scroll near container edges if table has horizontal overflow
        var cRect = container.getBoundingClientRect();
        if (e.clientX > cRect.right - 35) {
            container.scrollLeft += 8;
        } else if (e.clientX < cRect.left + 35) {
            container.scrollLeft -= 8;
        }

        // Keep vertical guide line aligned with the column boundary
        if (guide) {
            var thRect = currentTh.getBoundingClientRect();
            var guideX = thRect.right - cRect.left + container.scrollLeft;
            guide.style.left = Math.round(guideX) + 'px';
        }
    }

    function onPointerDown(e) {
        if (e.button !== 0) return; // Left mouse button only

        var colInfo = getColumnFromEvent(e);
        if (colInfo && colInfo.th) {
            e.preventDefault();
            e.stopPropagation();
            if (document.activeElement !== container && typeof container.focus === 'function') {
                try { container.focus({ preventScroll: true }); } catch (err) {}
            }

            isDragging = true;
            hasMoved = false;
            hasCaptured = false;
            startX = e.clientX;
            currentTh = colInfo.th;
            currentColName = colInfo.colName;
            startWidth = currentTh.getBoundingClientRect().width;
            currentPointerId = e.pointerId;

            attachWindowDragListeners();
            document.body.classList.add('grid-col-resizing');
            return;
        }

        var headerTh = e.target && e.target.closest ? e.target.closest('thead th.col-reorderable') : null;
        if (headerTh && !e.target.closest('.sort-btn, button, i[title]')) {
            var dataThs = getReorderableThs();
            var fromVis = dataThs.indexOf(headerTh);
            if (fromVis >= 0 && dataThs.length > 1) {
                isReorderCandidate = true;
                isReordering = false;
                reorderStartX = e.clientX;
                reorderTh = headerTh;
                reorderFromVisualIdx = fromVis;
                reorderDropSlot = fromVis;
            }
        }
    }

    function onPointerUp(e) {
        if (isReorderCandidate) {
            var wasReordering = isReordering;
            var fromIdx = reorderFromVisualIdx;
            var dropSlot = reorderDropSlot;

            isReorderCandidate = false;
            isReordering = false;
            reorderTh = null;
            reorderFromVisualIdx = -1;
            reorderDropSlot = -1;

            if (wasReordering) {
                try { container.releasePointerCapture(e.pointerId); } catch (err) {}
                if (dropIndicator) dropIndicator.style.display = 'none';
                document.body.classList.remove('grid-col-reordering');
                var draggingHeaders = table.querySelectorAll('thead th.dragging-col-header');
                for (var dh = 0; dh < draggingHeaders.length; dh++) {
                    draggingHeaders[dh].classList.remove('dragging-col-header');
                }
                suppressNextClick();

                if (e.type !== 'pointercancel' && dropSlot >= 0 && dropSlot !== fromIdx && dropSlot !== fromIdx + 1) {
                    var refReorder = container._dotNetRef;
                    if (refReorder && typeof refReorder.invokeMethodAsync === 'function') {
                        refReorder.invokeMethodAsync('MoveColumnToSlot', fromIdx, dropSlot);
                    }
                }
            }
            return;
        }

        if (!isDragging) return;
        if (e._gridResizeHandled) return;
        e._gridResizeHandled = true;

        detachWindowDragListeners();

        if (hasCaptured && currentPointerId !== null) {
            try { container.releasePointerCapture(currentPointerId); } catch (err) {}
        }
        hasCaptured = false;
        currentPointerId = null;

        if (guide) {
            guide.style.display = 'none';
        }

        document.body.classList.remove('grid-col-resizing');
        container.classList.remove('grid-col-hover');
        isDragging = false;

        if (hasMoved) {
            suppressNextClick();

            var finalWidth = Math.round(currentTh.getBoundingClientRect().width);
            var ref = container._dotNetRef;
            if (ref && typeof ref.invokeMethodAsync === 'function' && currentColName) {
                ref.invokeMethodAsync('SetColumnWidth', currentColName, finalWidth);
            }
        }
    }

    function onDblClick(e) {
        var colInfo = getColumnFromEvent(e);
        if (!colInfo || !colInfo.th) return;

        e.preventDefault();
        e.stopPropagation();

        autoFitColumn(colInfo);
    }

    function getCanvasFont(el, fallbackWeight, fallbackSize) {
        if (!el) return (fallbackWeight || '400') + ' ' + (fallbackSize || '12.5px') + ' Inter, sans-serif';
        var cs = window.getComputedStyle(el);
        if (cs && cs.fontSize && cs.fontFamily) {
            return (cs.fontStyle || 'normal') + ' ' + (cs.fontWeight || fallbackWeight || '400') + ' ' + cs.fontSize + ' ' + cs.fontFamily;
        }
        return (cs && cs.font) ? cs.font : ((fallbackWeight || '400') + ' ' + (fallbackSize || '12.5px') + ' Inter, sans-serif');
    }

    function measureTextWidth(text, fontStr) {
        if (!text) return 0;
        if (measureCtx) {
            measureCtx.font = fontStr;
            return measureCtx.measureText(text).width;
        }
        return text.length * 7.5;
    }

    function measureColumnTargetWidth(th, colIdx, colName, extraSamples) {
        var headerSpan = th.querySelector('.text-truncate');
        var sortBtn = th.querySelector('.sort-btn');
        var infoIcon = th.querySelector('i.bi-info-circle');
        var headerFont = getCanvasFont(headerSpan || th, '600', '12.5px');
        var headerText = colName || (headerSpan ? headerSpan.textContent.trim() : '');
        var sortWidth = sortBtn ? Math.ceil(sortBtn.getBoundingClientRect().width) : 20;
        var infoWidth = infoIcon ? 18 : 0;
        var maxContentWidth = Math.ceil(measureTextWidth(headerText, headerFont)) + 16 + 8 + 12 + sortWidth + infoWidth + 8;

        var sampleTd = table.querySelector('tbody tr td:not(.col-index):not([colspan])');
        var tdStyle = sampleTd ? window.getComputedStyle(sampleTd) : null;
        var cellFont = getCanvasFont(sampleTd || table, '400', '12.5px');
        var padLeft = tdStyle ? (parseFloat(tdStyle.paddingLeft) || 8) : 8;
        var padRight = tdStyle ? (parseFloat(tdStyle.paddingRight) || 8) : 8;
        var cellPad = padLeft + padRight + 8;
        var badgeExtra = 24;

        var rows = table.querySelectorAll('tbody tr');
        for (var i = 0; i < rows.length; i++) {
            var tr = rows[i];
            if (!tr.cells || tr.cells.length <= 1) continue;
            var cell = tr.cells[colIdx];
            if (!cell) continue;
            var badge = cell.querySelector('.badge');
            var rawText = badge ? badge.textContent : cell.textContent;
            var txt = rawText ? rawText.replace(/[\r\n\t]+/g, ' ').trim() : '';
            if (!txt) continue;
            var w = Math.ceil(measureTextWidth(txt, cellFont)) + cellPad + (badge ? badgeExtra : 0);
            if (w > maxContentWidth) {
                maxContentWidth = w;
            }
        }

        if (Array.isArray(extraSamples)) {
            for (var s = 0; s < extraSamples.length; s++) {
                var item = extraSamples[s];
                if (!item || !item.text) continue;
                var sw = Math.ceil(measureTextWidth(item.text, cellFont)) + cellPad + (item.isBadge ? badgeExtra : 0);
                if (sw > maxContentWidth) {
                    maxContentWidth = sw;
                }
            }
        }

        return Math.max(60, Math.min(1200, Math.round(maxContentWidth)));
    }

    function applyThWidth(th, widthPx) {
        th.style.width = widthPx + 'px';
        th.style.minWidth = widthPx + 'px';
        th.style.maxWidth = Math.max(widthPx, 1200) + 'px';
    }

    function autoFitColumn(colInfo) {
        if (isAutoFitting) return;
        var th = colInfo.th;
        var colIdx = th.cellIndex;
        if (colIdx < 1) return;

        var colName = colInfo.colName;
        var dataColIndex = isNaN(colInfo.colIndex) ? (colIdx - 1) : colInfo.colIndex;
        var currentWidth = Math.round(th.getBoundingClientRect().width);
        var ref = container._dotNetRef;

        if (ref && typeof ref.invokeMethodAsync === 'function' && colName) {
            isAutoFitting = true;
            ref.invokeMethodAsync('PrepareAutoFitColumn', dataColIndex, colName, currentWidth)
                .then(function (plan) {
                    if (!document.body.contains(th) || th.getAttribute('data-col-name') !== colName) {
                        return;
                    }
                    if (plan && plan.isRestore && plan.width > 0) {
                        applyThWidth(th, Math.round(plan.width));
                        return;
                    }
                    var samples = plan && Array.isArray(plan.samples) ? plan.samples : [];
                    var finalWidth = measureColumnTargetWidth(th, colIdx, colName, samples);
                    if (Math.abs(finalWidth - currentWidth) <= 2) {
                        return;
                    }
                    applyThWidth(th, finalWidth);
                    if (container._dotNetRef === ref) {
                        ref.invokeMethodAsync('CommitColumnAutoFit', colName, currentWidth, finalWidth).catch(function () {});
                    }
                })
                .catch(function () {
                    if (document.body.contains(th)) {
                        var fallbackWidth = measureColumnTargetWidth(th, colIdx, colName, null);
                        applyThWidth(th, fallbackWidth);
                    }
                })
                .finally(function () {
                    isAutoFitting = false;
                });
            return;
        }

        var finalWidth = measureColumnTargetWidth(th, colIdx, colName, null);
        applyThWidth(th, finalWidth);
    }

    function onPointerLeave() {
        if (!isDragging && !isReordering) {
            container.classList.remove('grid-col-hover');
        }
    }

    function onKeyDown(e) {
        if (!e || e.altKey) return;

        var isHorizontalKey = (e.key === 'ArrowLeft' || e.key === 'ArrowRight');
        var isVerticalKey = (e.key === 'ArrowUp' || e.key === 'ArrowDown');
        if (!isHorizontalKey && !isVerticalKey) return;

        var isJump = isHorizontalKey && (e.ctrlKey || e.metaKey) && !e.shiftKey;
        var isStep = e.shiftKey && !(e.ctrlKey || e.metaKey);
        if (!isJump && !isStep) return;

        var target = e.target;
        if (target) {
            var tag = target.tagName;
            if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable) {
                return;
            }
            if (target.closest && target.closest('.monaco-editor')) {
                return;
            }
        }

        e.preventDefault();
        e.stopPropagation();

        if (isHorizontalKey) {
            var maxScrollLeft = Math.max(0, container.scrollWidth - container.clientWidth);
            if (isJump) {
                container.scrollLeft = (e.key === 'ArrowLeft') ? 0 : maxScrollLeft;
                return;
            }

            var stepPx = 140;
            var hDelta = (e.key === 'ArrowLeft') ? -stepPx : stepPx;
            container.scrollLeft = Math.max(0, Math.min(maxScrollLeft, container.scrollLeft + hDelta));
            return;
        }

        // Shift + ArrowUp / ArrowDown: ~120px (~5 rows) step, row-scaled on 400k+ virtualized grids.
        var maxScrollTop = Math.max(0, container.scrollHeight - container.clientHeight);
        var verticalStepPx = 120;
        if (container.scrollHeight > 9000000 || (container._totalRowCount && container._totalRowCount > 400000)) {
            var totalRows = container._totalRowCount || Math.round(container.scrollHeight / 24);
            var pxPerRow = maxScrollTop / Math.max(1, totalRows);
            verticalStepPx = Math.max(1, 5 * pxPerRow);
        }
        var vDelta = (e.key === 'ArrowUp') ? -verticalStepPx : verticalStepPx;
        container.scrollTop = Math.max(0, Math.min(maxScrollTop, container.scrollTop + vDelta));
    }

    container.addEventListener('pointermove', onPointerMove);
    container.addEventListener('pointerdown', onPointerDown);
    container.addEventListener('pointerup', onPointerUp);
    container.addEventListener('pointercancel', onPointerUp);
    container.addEventListener('pointerleave', onPointerLeave);
    container.addEventListener('dblclick', onDblClick);
    container.addEventListener('keydown', onKeyDown);

    container._cleanupResizers = function () {
        detachWindowDragListeners();
        container.removeEventListener('pointermove', onPointerMove);
        container.removeEventListener('pointerdown', onPointerDown);
        container.removeEventListener('pointerup', onPointerUp);
        container.removeEventListener('pointercancel', onPointerUp);
        container.removeEventListener('pointerleave', onPointerLeave);
        container.removeEventListener('dblclick', onDblClick);
        container.removeEventListener('keydown', onKeyDown);
        container._hasGridResizer = false;
        container._dotNetRef = null;
    };

    return true;
};

window.destroyGridColumnResizers = function (containerId) {
    var container = document.getElementById(containerId);
    if (container && typeof container._cleanupResizers === 'function') {
        container._cleanupResizers();
    }
};

window.initTabStripWheelScroll = function (containerId) {
    var container = document.getElementById(containerId);
    if (!container || container._wheelInit) return;
    container._wheelInit = true;
    container.addEventListener('wheel', function (e) {
        if (e.deltaY !== 0) {
            e.preventDefault();
            container.scrollLeft += e.deltaY;
        }
    }, { passive: false });
};

window.scrollActiveTabIntoView = function (containerId) {
    var container = document.getElementById(containerId);
    if (!container) return;
    var activeTab = container.querySelector('.ssms-tab.active');
    if (activeTab && typeof activeTab.scrollIntoView === 'function') {
        activeTab.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'nearest' });
    }
};

window.toggleQueryEditorComment = function (editorId) {
    if (typeof monaco === 'undefined' || !monaco.editor) return false;
    var editors = monaco.editor.getEditors();
    var editor = null;
    
    for (var i = 0; i < editors.length; i++) {
        var e = editors[i];
        var container = e.getContainerDomNode();
        if (container && (container.id === editorId || (container.parentElement && container.parentElement.id === editorId) || (container.closest && container.closest('#' + editorId)))) {
            editor = e;
            break;
        }
    }
    
    if (!editor && editors.length > 0) {
        editor = editors[0];
    }
    
    if (!editor) return false;
    
    editor.focus();
    editor.trigger('toolbar', 'editor.action.commentLine', null);
    return true;
};

window.userSettings = {
    autoGenerateAliases: false,
    useAsKeyword: false,
    keepInClauseOnSingleLine: true,
    formattingStyle: 'Default'
};

window.setUserSettings = function (settings) {
    if (settings) {
        window.userSettings = settings;
    }
};

window.generateTableAlias = function (tableName, existingAliases) {
    if (!tableName) return "T";
    var cleanName = tableName.replace(/[\[\]]/g, "").trim();
    if (cleanName.indexOf('.') !== -1) {
        cleanName = cleanName.split('.').pop().trim();
    }
    cleanName = cleanName.replace(/^(?:tbl_|vw_|tbl|vw)(?=[a-zA-Z])/i, "");
    
    var alias = "";
    if (cleanName.indexOf('_') !== -1) {
        var parts = cleanName.split('_').filter(Boolean);
        for (var i = 0; i < parts.length; i++) {
            if (parts[i].length > 0) {
                alias += parts[i][0];
            }
        }
    } else {
        var capitals = cleanName.match(/[A-Z]/g);
        if (capitals && capitals.length > 1) {
            alias = capitals.join('');
        } else {
            alias = cleanName[0];
        }
    }
    
    alias = alias.toUpperCase();
    if (!alias) alias = "T";
    
    var reserved = new Set(['ON', 'IN', 'OR', 'BY', 'AS', 'TO', 'IS', 'AT', 'DO', 'IF', 'GO', 'NO', 'ADD', 'ALL', 'AND', 'SET', 'FOR', 'NOT', 'OUT', 'TOP', 'USE', 'KEY', 'ROW']);
    var finalAlias = reserved.has(alias) ? (alias + "1") : alias;
    var suffix = 2;
    var upperExisting = new Set();
    if (existingAliases) {
        existingAliases.forEach(function (a) {
            if (a) upperExisting.add(String(a).toUpperCase());
        });
    }
    
    while (upperExisting.has(finalAlias)) {
        finalAlias = alias + suffix;
        suffix++;
    }
    
    return finalAlias;
};

// SQL Profiler: Scroll to latest event
window.profilerScrollToLatest = function (containerId, newestFirst) {
    requestAnimationFrame(function () {
        var el = document.getElementById(containerId);
        if (!el) return;
        if (newestFirst) {
            el.scrollTop = 0;
        } else {
            el.scrollTop = el.scrollHeight;
        }
    });
};





// SQL Profiler: Resizable Splitter (resizes top grid panel, matching SQL Compare)
window.initProfilerSplitter = function (dotNetRef) {
    var splitter = document.getElementById('profiler-inspector-splitter');
    var grid = document.getElementById('profiler-grid-container');
    var mainBox = document.querySelector('.profiler-main-box');

    if (splitter && grid && !splitter._hasSplitterHandler) {
        splitter._hasSplitterHandler = true;
        splitter.addEventListener('pointerdown', function (e) {
            e.preventDefault();
            try { splitter.setPointerCapture(e.pointerId); } catch (err) {}

            var startY = e.clientY;
            var startHeight = grid.offsetHeight;
            var minHeight = 80;
            var maxContainerHeight = mainBox ? mainBox.offsetHeight : (window.innerHeight - 200);
            var maxHeight = Math.max(minHeight + 40, maxContainerHeight - 110);
            var lastHeight = startHeight;
        var layoutRaf = null;
            var rafId = null;

            splitter.classList.add('dragging');
            document.body.style.cursor = 'row-resize';
            document.body.style.userSelect = 'none';

            function onPointerMove(moveEvent) {
                var deltaY = moveEvent.clientY - startY;
                var newHeight = Math.round(Math.max(minHeight, Math.min(maxHeight, startHeight + deltaY)));
                lastHeight = newHeight;
                grid.style.height = newHeight + 'px';
                grid.style.flex = '0 0 ' + newHeight + 'px';

                if (!rafId) {
                    rafId = requestAnimationFrame(function () {
                        rafId = null;
                        window.dispatchEvent(new Event('resize'));
                    });
                }
            }

            function onPointerUp(upEvent) {
            if (layoutRaf) {
                cancelAnimationFrame(layoutRaf);
                layoutRaf = null;
            }
                try { splitter.releasePointerCapture(upEvent.pointerId); } catch (err) {}
                splitter.removeEventListener('pointermove', onPointerMove);
                splitter.removeEventListener('pointerup', onPointerUp);
                splitter.removeEventListener('pointercancel', onPointerUp);
                window.removeEventListener('pointerup', onPointerUp);
                window.removeEventListener('pointercancel', onPointerUp);
                if (rafId) {
                    cancelAnimationFrame(rafId);
                    rafId = null;
                }
                splitter.classList.remove('dragging');
                document.body.style.cursor = '';
                document.body.style.userSelect = '';
                if (rafId) {
                    cancelAnimationFrame(rafId);
                    rafId = null;
                }
                window.dispatchEvent(new Event('resize'));

                if (dotNetRef && typeof dotNetRef.invokeMethodAsync === 'function') {
                    dotNetRef.invokeMethodAsync('SetGridHeight', lastHeight);
                }
            }

            splitter.addEventListener('pointermove', onPointerMove);
            splitter.addEventListener('pointerup', onPointerUp);
            splitter.addEventListener('pointercancel', onPointerUp);
            window.addEventListener('pointerup', onPointerUp);
            window.addEventListener('pointercancel', onPointerUp);
        });
    }

    return true;
};

window.resetGridScrollTop = function (containerId) { var el = document.getElementById(containerId); if (el) el.scrollTop = 0; };
window.getGridViewportMetrics = function (containerId) {
    return new Promise(function (resolve) {
        window.requestAnimationFrame(function () {
            var el = document.getElementById(containerId);
            resolve(el ? [el.scrollTop, el.clientHeight] : null);
        });
    });
};
window.triggerWindowResize = function () {
    window.dispatchEvent(new Event('resize'));
};


window.initGridVirtualScroll = function (containerId, dotNetRef, totalRowCount) {
    var container = document.getElementById(containerId);
    if (!container) return false;

    if (totalRowCount !== undefined) {
        container._totalRowCount = totalRowCount;
    }

    if (container._hasVirtualScroll) {
        container._dotNetRef = dotNetRef;
        return true;
    }
    container._hasVirtualScroll = true;
    container._dotNetRef = dotNetRef;

    var ticking = false;

    function handleScroll() {
        if (!ticking) {
            ticking = true;
            window.requestAnimationFrame(function () {
                if (container && container._dotNetRef) {
                    try {
                        container._dotNetRef.invokeMethodAsync('OnVirtualScroll', container.scrollTop, container.clientHeight);
                    } catch (e) {}
                }
                ticking = false;
            });
        }
    }

    function handleWheel(e) {
        if (e.shiftKey) return;
        if (container.scrollHeight > 9000000 || (container._totalRowCount && container._totalRowCount > 400000)) {
            e.preventDefault();
            var maxScroll = Math.max(1, container.scrollHeight - container.clientHeight);
            var pxPerRow = maxScroll / container._totalRowCount;
            var step = Math.max(1, Math.round(Math.abs(e.deltaY) / 33));
            var rowsToScroll = Math.sign(e.deltaY) * Math.min(30, step);
            var newTop = container.scrollTop + (rowsToScroll * pxPerRow);
            container.scrollTop = Math.max(0, Math.min(maxScroll, newTop));
        }
    }

    container.addEventListener('scroll', handleScroll, { passive: true });
    container.addEventListener('wheel', handleWheel, { passive: false });

    var resizeTimer = null;
    function handleResize() {
        if (resizeTimer) clearTimeout(resizeTimer);
        resizeTimer = setTimeout(function () {
            if (container && container._dotNetRef) {
                try {
                    container._dotNetRef.invokeMethodAsync('OnVirtualScroll', container.scrollTop, container.clientHeight);
                } catch (e) {}
            }
        }, 150);
    }
    window.addEventListener('resize', handleResize, { passive: true });

    setTimeout(function () {
        if (container && container._dotNetRef) {
            try {
                container._dotNetRef.invokeMethodAsync('OnVirtualScroll', container.scrollTop, container.clientHeight);
            } catch (e) {}
        }
    }, 20);

    return true;
};

window.initResultSetSplitters = function (containerId) {
    var container = document.getElementById(containerId || 'results-multi-container');
    if (!container) return false;

    var splitters = container.querySelectorAll('.sql-compare-splitter');
    splitters.forEach(function (splitter) {
        if (splitter._hasMultiSplitterHandler) return;
        splitter._hasMultiSplitterHandler = true;

        splitter.addEventListener('pointerdown', function (e) {
            e.preventDefault();
            try { splitter.setPointerCapture(e.pointerId); } catch (err) {}

            var prevPane = splitter.previousElementSibling;
            if (!prevPane) return;

            var startY = e.clientY;
            var startHeight = prevPane.offsetHeight;
            var minHeight = 50;
            var maxHeight = Math.max(minHeight, Math.max(container.offsetHeight * 2, 800));
            var layoutRaf = null;
            var rafId = null;

            splitter.classList.add('dragging');
            document.body.style.cursor = 'row-resize';
            document.body.style.userSelect = 'none';

            function onPointerMove(moveEvent) {
                var deltaY = moveEvent.clientY - startY;
                var newHeight = Math.round(Math.max(minHeight, Math.min(maxHeight, startHeight + deltaY)));
                prevPane.style.flex = '0 0 ' + newHeight + 'px';
                prevPane.style.height = newHeight + 'px';

                if (!rafId) {
                    rafId = requestAnimationFrame(function () {
                        rafId = null;
                        window.dispatchEvent(new Event('resize'));
                    });
                }
            }

            function onPointerUp(upEvent) {
            if (layoutRaf) {
                cancelAnimationFrame(layoutRaf);
                layoutRaf = null;
            }
                try { splitter.releasePointerCapture(upEvent.pointerId); } catch (err) {}
                splitter.removeEventListener('pointermove', onPointerMove);
                splitter.removeEventListener('pointerup', onPointerUp);
                splitter.removeEventListener('pointercancel', onPointerUp);
                window.removeEventListener('pointerup', onPointerUp);
                window.removeEventListener('pointercancel', onPointerUp);
                if (rafId) {
                    cancelAnimationFrame(rafId);
                    rafId = null;
                }
                splitter.classList.remove('dragging');
                document.body.style.cursor = '';
                document.body.style.userSelect = '';
                window.dispatchEvent(new Event('resize'));
            }

            splitter.addEventListener('pointermove', onPointerMove);
            splitter.addEventListener('pointerup', onPointerUp);
            splitter.addEventListener('pointercancel', onPointerUp);
            window.addEventListener('pointerup', onPointerUp);
            window.addEventListener('pointercancel', onPointerUp);
        });
    });

    return true;
};


window.positionContextMenu = function (elOrId, x, y) {
    var el = (typeof elOrId === 'string') ? document.getElementById(elOrId) : elOrId;
    if (!el) return;

    var rect = el.getBoundingClientRect();
    var vh = window.innerHeight;
    var vw = window.innerWidth;

    var top = y;
    var left = x;

    // Auto-flip UPWARDS if opening downwards would overflow the viewport:
    if (y + rect.height > vh - 10) {
        if (y - rect.height >= 10) {
            top = y - rect.height;
        } else {
            top = Math.max(10, vh - rect.height - 10);
        }
    }

    // Auto-flip LEFTWARDS if opening to the right would overflow the viewport:
    if (x + rect.width > vw - 10) {
        if (x - rect.width >= 10) {
            left = x - rect.width;
        } else {
            left = Math.max(10, vw - rect.width - 10);
        }
    }

    el.style.top = Math.round(top) + 'px';
    el.style.left = Math.round(left) + 'px';
    el.style.visibility = 'visible';
};

window.computeAnchoredPopoverPosition = function (anchorId, popoverId, focusInputId) {
    var anchor = document.getElementById(anchorId);
    var popover = document.getElementById(popoverId);
    if (!anchor || !popover) return null;

    var anchorRect = anchor.getBoundingClientRect();
    var popRect = popover.getBoundingClientRect();
    var vh = window.innerHeight;
    var vw = window.innerWidth;

    var top = anchorRect.bottom + 6;
    if (top + popRect.height > vh - 10) {
        var flippedTop = anchorRect.top - popRect.height - 6;
        top = flippedTop >= 10 ? flippedTop : Math.max(10, vh - popRect.height - 10);
    }

    var left = anchorRect.right - popRect.width;
    if (left < 10) {
        left = 10;
    } else if (left + popRect.width > vw - 10) {
        left = Math.max(10, vw - popRect.width - 10);
    }

    top = Math.round(top);
    left = Math.round(left);
    popover.style.top = top + 'px';
    popover.style.left = left + 'px';
    popover.style.visibility = 'visible';

    if (focusInputId) {
        var input = document.getElementById(focusInputId);
        if (input) {
            input.focus();
            if (typeof input.select === 'function') {
                input.select();
            }
        }
    }

    return [top, left];
};

window.initSpDebuggerGutter = function (editorId, dotNetHelper) {
    function tryAttach() {
        var editors = (window.blazorMonaco && window.blazorMonaco.editors) ? window.blazorMonaco.editors : [];
        var holder = editors.find(function (h) { return h.id === editorId; });
        if (!holder || !holder.editor) {
            return false;
        }
        var editor = holder.editor;
        if (editor._spGutterAttached) return true;
        editor._spGutterAttached = true;

        editor.onMouseDown(function (e) {
            if (e && e.target && (e.target.type === 2 || e.target.type === 3 || e.target.type === 4)) {
                if (e.target.position && e.target.position.lineNumber) {
                    dotNetHelper.invokeMethodAsync('OnGutterBreakpointClick', e.target.position.lineNumber);
                }
            }
        });
        return true;
    }

    if (!tryAttach()) {
        var attempts = 0;
        var interval = setInterval(function () {
            attempts++;
            if (tryAttach() || attempts > 20) {
                clearInterval(interval);
            }
        }, 150);
    }
};

// Per-tab Monaco ITextModel + ViewState manager (preserves cursor, selection, scroll, and Undo/Redo per tab)
(function initQueryTabStateManager() {
    var storesByEditor = new Map();

    function getStore(editorId) {
        var key = editorId || 'query-editor';
        var store = storesByEditor.get(key);
        if (!store) {
            store = new Map();
            storesByEditor.set(key, store);
        }
        return store;
    }

    function resolveQueryTabEditor(editorId) {
        var bm = window.blazorMonaco;
        if (bm && bm.editor && typeof bm.editor.getEditor === 'function') {
            var direct = bm.editor.getEditor(editorId, true);
            if (direct) return direct;
        }
        if (bm && Array.isArray(bm.editors)) {
            var holder = bm.editors.find(function (h) { return h && h.id === editorId; });
            if (holder && holder.editor) return holder.editor;
        }
        if (typeof monaco !== 'undefined' && monaco.editor && typeof monaco.editor.getEditors === 'function') {
            var editors = monaco.editor.getEditors() || [];
            if (editorId) {
                for (var i = 0; i < editors.length; i++) {
                    var c = typeof editors[i].getContainerDomNode === 'function' ? editors[i].getContainerDomNode() : null;
                    if (c && (c.id === editorId || (c.closest && c.closest('#' + editorId)))) {
                        return editors[i];
                    }
                }
            }
            if (editors.length > 0) return editors[0];
        }
        return null;
    }

    function normalizeFallbackState(fallbackState) {
        if (!fallbackState) {
            return { cursorLineNumber: 1, cursorColumn: 1, scrollTop: 0, scrollLeft: 0 };
        }
        var line = Number(fallbackState.cursorLineNumber !== undefined ? fallbackState.cursorLineNumber : fallbackState.CursorLineNumber) || 1;
        var col = Number(fallbackState.cursorColumn !== undefined ? fallbackState.cursorColumn : fallbackState.CursorColumn) || 1;
        var st = Number(fallbackState.scrollTop !== undefined ? fallbackState.scrollTop : fallbackState.ScrollTop) || 0;
        var sl = Number(fallbackState.scrollLeft !== undefined ? fallbackState.scrollLeft : fallbackState.ScrollLeft) || 0;
        return {
            cursorLineNumber: line > 0 ? line : 1,
            cursorColumn: col > 0 ? col : 1,
            scrollTop: st >= 0 ? st : 0,
            scrollLeft: sl >= 0 ? sl : 0
        };
    }

    function applyViewStateOrFallback(editor, entry, fallbackState) {
        if (!editor || !entry) return;
        if (entry.viewState && typeof editor.restoreViewState === 'function') {
            try {
                editor.restoreViewState(entry.viewState);
                return;
            } catch (e) { }
        }
        var fb = normalizeFallbackState(fallbackState || entry);
        var model = typeof editor.getModel === 'function' ? editor.getModel() : null;
        var maxLine = model && typeof model.getLineCount === 'function' ? model.getLineCount() : fb.cursorLineNumber;
        var targetLine = Math.max(1, Math.min(fb.cursorLineNumber, maxLine || 1));
        var maxCol = model && typeof model.getLineMaxColumn === 'function' ? model.getLineMaxColumn(targetLine) : fb.cursorColumn;
        var targetCol = Math.max(1, Math.min(fb.cursorColumn, maxCol || fb.cursorColumn));

        if (typeof editor.setPosition === 'function') {
            editor.setPosition({ lineNumber: targetLine, column: targetCol });
        }
        if (typeof editor.setScrollTop === 'function') {
            editor.setScrollTop(fb.scrollTop);
        }
        if (typeof editor.setScrollLeft === 'function') {
            editor.setScrollLeft(fb.scrollLeft);
        }
    }

    function readLiveMetricsIntoEntry(editor, entry) {
        if (!editor || !entry) return;
        if (typeof editor.getPosition === 'function') {
            var pos = editor.getPosition();
            if (pos && pos.lineNumber > 0) {
                entry.cursorLineNumber = pos.lineNumber;
                entry.cursorColumn = pos.column > 0 ? pos.column : 1;
            }
        }
        if (typeof editor.getScrollTop === 'function') {
            var st = editor.getScrollTop();
            if (typeof st === 'number' && !isNaN(st)) entry.scrollTop = Math.max(0, st);
        }
        if (typeof editor.getScrollLeft === 'function') {
            var sl = editor.getScrollLeft();
            if (typeof sl === 'number' && !isNaN(sl)) entry.scrollLeft = Math.max(0, sl);
        }
    }

    function captureEntryState(editor, editorId, tabId) {
        if (!editor || !tabId) return null;
        var tabKey = String(tabId);
        var store = getStore(editorId);
        var entry = store.get(tabKey);
        var model = typeof editor.getModel === 'function' ? editor.getModel() : null;
        var validModel = model && !(typeof model.isDisposed === 'function' && model.isDisposed()) ? model : null;

        if (!entry) {
            entry = {
                model: validModel,
                viewState: null,
                cursorLineNumber: 1,
                cursorColumn: 1,
                scrollTop: 0,
                scrollLeft: 0,
                restorePending: false,
                restoreTimer: null
            };
            store.set(tabKey, entry);
        } else if (validModel && String(editor._activeQueryTabId || '') === tabKey) {
            entry.model = validModel;
        }

        if (String(editor._activeQueryTabId || '') === tabKey && !editor._isSwitchingTabModel && !entry.restorePending) {
            if (typeof editor.saveViewState === 'function') {
                try {
                    var vs = editor.saveViewState();
                    if (vs) entry.viewState = vs;
                } catch (e) { }
            }
            readLiveMetricsIntoEntry(editor, entry);
        }

        var contentModel = (entry.model && !(typeof entry.model.isDisposed === 'function' && entry.model.isDisposed()))
            ? entry.model
            : validModel;
        var content = contentModel && typeof contentModel.getValue === 'function'
            ? contentModel.getValue()
            : (typeof editor.getValue === 'function' ? editor.getValue() : '');

        return {
            tabId: tabKey,
            content: content,
            cursorLineNumber: entry.cursorLineNumber || 1,
            cursorColumn: entry.cursorColumn || 1,
            scrollTop: entry.scrollTop || 0,
            scrollLeft: entry.scrollLeft || 0
        };
    }

    function attachTabTracking(editor, editorId) {
        if (!editor || editor._exploreDbTabTrackingAttached) return;
        editor._exploreDbTabTrackingAttached = true;

        if (typeof editor.onDidChangeCursorSelection === 'function') {
            editor.onDidChangeCursorSelection(function () {
                if (editor._isSwitchingTabModel) return;
                var activeKey = editor._activeQueryTabId ? String(editor._activeQueryTabId) : '';
                if (!activeKey) return;
                var entry = getStore(editorId).get(activeKey);
                if (entry && entry.restorePending) return;
                captureEntryState(editor, editorId, activeKey);
            });
        }

        if (typeof editor.onDidScrollChange === 'function') {
            editor.onDidScrollChange(function () {
                if (editor._isSwitchingTabModel) return;
                var activeKey = editor._activeQueryTabId ? String(editor._activeQueryTabId) : '';
                if (!activeKey) return;
                var entry = getStore(editorId).get(activeKey);
                if (entry && entry.restorePending) return;

                if (editor._exploreDbScrollSaveTimer) {
                    clearTimeout(editor._exploreDbScrollSaveTimer);
                }
                editor._exploreDbScrollSaveTimer = setTimeout(function () {
                    editor._exploreDbScrollSaveTimer = null;
                    if (editor._isSwitchingTabModel) return;
                    var currentKey = editor._activeQueryTabId ? String(editor._activeQueryTabId) : '';
                    if (currentKey !== activeKey) return;
                    var curEntry = getStore(editorId).get(currentKey);
                    if (curEntry && curEntry.restorePending) return;
                    captureEntryState(editor, editorId, currentKey);
                }, 60);
            });
        }

        if (typeof editor.dispose === 'function' && !editor._exploreDbDisposeWrapped) {
            editor._exploreDbDisposeWrapped = true;
            var origDispose = editor.dispose.bind(editor);
            editor.dispose = function () {
                if (editor._exploreDbScrollSaveTimer) {
                    clearTimeout(editor._exploreDbScrollSaveTimer);
                    editor._exploreDbScrollSaveTimer = null;
                }
                var activeKey = editor._activeQueryTabId ? String(editor._activeQueryTabId) : '';
                if (activeKey) {
                    var activeEntry = getStore(editorId).get(activeKey);
                    if (activeEntry) activeEntry.restorePending = false;
                    captureEntryState(editor, editorId, activeKey);
                }
                return origDispose();
            };
        }
    }

    function getOrCreateTabModel(editorId, tabKey, content) {
        var store = getStore(editorId);
        var entry = store.get(tabKey);
        var text = String(content ?? '');
        var model = entry && entry.model && !(typeof entry.model.isDisposed === 'function' && entry.model.isDisposed())
            ? entry.model
            : null;

        if (!model && typeof monaco !== 'undefined' && monaco.editor && monaco.Uri && typeof monaco.Uri.parse === 'function') {
            var uriStr = 'inmemory://exploredb/tabs/' + encodeURIComponent(editorId || 'query-editor') + '/' + encodeURIComponent(tabKey) + '.sql';
            var uri = monaco.Uri.parse(uriStr);
            if (typeof monaco.editor.getModel === 'function') {
                var existing = monaco.editor.getModel(uri);
                if (existing && !(typeof existing.isDisposed === 'function' && existing.isDisposed())) {
                    model = existing;
                }
            }
            if (!model && typeof monaco.editor.createModel === 'function') {
                model = monaco.editor.createModel(text, 'sql', uri);
            }
        }

        if (model && typeof model.getValue === 'function' && model.getValue() !== text) {
            model.setValue(text);
        }

        if (!entry) {
            entry = {
                model: model,
                viewState: null,
                cursorLineNumber: 1,
                cursorColumn: 1,
                scrollTop: 0,
                scrollLeft: 0,
                restorePending: false,
                restoreTimer: null
            };
            store.set(tabKey, entry);
        } else {
            entry.model = model;
        }
        return entry;
    }

    window.captureQueryTabState = function (editorId, tabId) {
        var edKey = editorId || 'query-editor';
        var editor = resolveQueryTabEditor(edKey);
        if (!editor) return null;
        attachTabTracking(editor, edKey);
        var targetKey = tabId || editor._activeQueryTabId;
        if (!targetKey) return null;
        return captureEntryState(editor, edKey, targetKey);
    };

    window.activateQueryTabModel = function (editorId, prevTabId, nextTabId, nextContent, fallbackState) {
        var edKey = editorId || 'query-editor';
        var editor = resolveQueryTabEditor(edKey);
        if (!editor || !nextTabId) return null;

        attachTabTracking(editor, edKey);

        if (editor._exploreDbScrollSaveTimer) {
            clearTimeout(editor._exploreDbScrollSaveTimer);
            editor._exploreDbScrollSaveTimer = null;
        }

        var nextKey = String(nextTabId);
        var effectivePrevKey = prevTabId
            ? String(prevTabId)
            : (editor._activeQueryTabId && String(editor._activeQueryTabId) !== nextKey ? String(editor._activeQueryTabId) : '');

        var prevSnapshot = null;
        if (effectivePrevKey && effectivePrevKey !== nextKey) {
            prevSnapshot = captureEntryState(editor, edKey, effectivePrevKey);
        }

        var nextEntry = getOrCreateTabModel(edKey, nextKey, nextContent);
        if (nextEntry.restoreTimer) {
            clearTimeout(nextEntry.restoreTimer);
            nextEntry.restoreTimer = null;
        }
        nextEntry.restorePending = true;
        nextEntry.restoreTimer = setTimeout(function () {
            nextEntry.restoreTimer = null;
            nextEntry.restorePending = false;
        }, 300);

        editor._isSwitchingTabModel = true;
        editor._activeQueryTabId = nextKey;
        try {
            if (nextEntry.model && typeof editor.setModel === 'function') {
                var currentModel = typeof editor.getModel === 'function' ? editor.getModel() : null;
                if (currentModel !== nextEntry.model) {
                    editor.setModel(nextEntry.model);
                }
            } else if (typeof editor.setValue === 'function') {
                editor.setValue(String(nextContent ?? ''));
            }
            applyViewStateOrFallback(editor, nextEntry, fallbackState);
        } finally {
            editor._isSwitchingTabModel = false;
        }

        return prevSnapshot;
    };

    window.finalizeQueryTabViewRestore = function (editorId, tabId, fallbackState) {
        var edKey = editorId || 'query-editor';
        var editor = resolveQueryTabEditor(edKey);
        if (!editor || !tabId) return;

        var tabKey = String(tabId);
        if (String(editor._activeQueryTabId || '') !== tabKey) return;

        var entry = getStore(edKey).get(tabKey);
        if (!entry) return;

        if (entry.restoreTimer) {
            clearTimeout(entry.restoreTimer);
            entry.restoreTimer = null;
        }

        editor._isSwitchingTabModel = true;
        try {
            if (typeof editor.layout === 'function') {
                editor.layout();
            }
            applyViewStateOrFallback(editor, entry, fallbackState);
            entry.restorePending = false;
            readLiveMetricsIntoEntry(editor, entry);
        } finally {
            editor._isSwitchingTabModel = false;
        }
    };

    window.resetQueryTabViewState = function (editorId, tabId) {
        var edKey = editorId || 'query-editor';
        var store = getStore(edKey);
        if (tabId) {
            var entry = store.get(String(tabId));
            if (entry) {
                entry.viewState = null;
                entry.cursorLineNumber = 1;
                entry.cursorColumn = 1;
                entry.scrollTop = 0;
                entry.scrollLeft = 0;
                entry.restorePending = false;
            }
        }
        var editor = resolveQueryTabEditor(edKey);
        if (editor && (!tabId || String(editor._activeQueryTabId || '') === String(tabId))) {
            editor._isSwitchingTabModel = true;
            try {
                if (typeof editor.setPosition === 'function') editor.setPosition({ lineNumber: 1, column: 1 });
                if (typeof editor.setScrollTop === 'function') editor.setScrollTop(0);
                if (typeof editor.setScrollLeft === 'function') editor.setScrollLeft(0);
            } finally {
                editor._isSwitchingTabModel = false;
            }
        }
    };

    window.disposeQueryTabModels = function (editorId, tabIds) {
        if (!Array.isArray(tabIds) || tabIds.length === 0) return;
        var edKey = editorId || 'query-editor';
        var store = getStore(edKey);
        var editor = resolveQueryTabEditor(edKey);
        var activeKey = editor && editor._activeQueryTabId ? String(editor._activeQueryTabId) : '';

        for (var i = 0; i < tabIds.length; i++) {
            var key = String(tabIds[i]);
            var entry = store.get(key);
            if (!entry) continue;
            if (entry.restoreTimer) {
                clearTimeout(entry.restoreTimer);
                entry.restoreTimer = null;
            }
            if (key === activeKey && editor) {
                continue;
            }
            try {
                if (entry.model && !(typeof entry.model.isDisposed === 'function' && entry.model.isDisposed()) && typeof entry.model.dispose === 'function') {
                    entry.model.dispose();
                }
            } catch (e) { }
            store.delete(key);
        }
    };

    window.getCachedQueryTabCount = function (editorId) {
        return getStore(editorId || 'query-editor').size;
    };
})();

(function () {
    var sentinelState = {
        observer: null,
        container: null,
        sentinel: null,
        dotNetRef: null,
        loading: false,
        rafId: null
    };

    function syncClearUi(inputEl, clearBtnEl) {
        if (!inputEl) return;
        var hasText = !!(inputEl.value && inputEl.value.length > 0);
        if (hasText) {
            inputEl.classList.add('border-end-0');
            if (clearBtnEl) clearBtnEl.classList.remove('d-none');
        } else {
            inputEl.classList.remove('border-end-0');
            if (clearBtnEl) clearBtnEl.classList.add('d-none');
        }
    }

    function triggerLoad() {
        if (sentinelState.loading || !sentinelState.dotNetRef) return;
        sentinelState.loading = true;
        Promise.resolve(sentinelState.dotNetRef.invokeMethodAsync('LoadMoreResultsBatch'))
            .catch(function () {
                sentinelState.loading = false;
            });
    }

    function checkVisibleAndLoad() {
        if (sentinelState.loading || !sentinelState.sentinel || !sentinelState.container || !sentinelState.dotNetRef) {
            return;
        }
        if (!document.body.contains(sentinelState.sentinel) || !document.body.contains(sentinelState.container)) {
            return;
        }
        var cRect = sentinelState.container.getBoundingClientRect();
        var sRect = sentinelState.sentinel.getBoundingClientRect();
        if (cRect.height > 0 && sRect.top <= cRect.bottom + 280) {
            triggerLoad();
        }
    }

    window.qbSearchInterop = {
        attachSearchInput: function (inputEl, clearBtnEl, dotNetRef, initialValue, delayMs) {
            if (!inputEl) return;
            inputEl._qbClearBtn = clearBtnEl || null;
            inputEl._qbDotNetRef = dotNetRef || null;

            if (inputEl._qbAttached) {
                return;
            }
            inputEl._qbAttached = true;

            var delay = (typeof delayMs === 'number' && delayMs >= 0) ? delayMs : 140;
            inputEl.value = initialValue || '';
            syncClearUi(inputEl, clearBtnEl);

            var timerId = null;

            function flushNow(val) {
                if (timerId !== null) {
                    clearTimeout(timerId);
                    timerId = null;
                }
                var ref = inputEl._qbDotNetRef;
                if (ref && document.body.contains(inputEl)) {
                    ref.invokeMethodAsync('OnDebouncedSearchChanged', val).catch(function () {});
                }
            }

            inputEl._qbCancelDebounce = function () {
                if (timerId !== null) {
                    clearTimeout(timerId);
                    timerId = null;
                }
            };

            inputEl.addEventListener('input', function () {
                syncClearUi(inputEl, inputEl._qbClearBtn);
                inputEl._qbCancelDebounce();
                timerId = setTimeout(function () {
                    timerId = null;
                    flushNow(inputEl.value || '');
                }, delay);
            });

            inputEl.addEventListener('keydown', function (e) {
                if (e.key === 'Enter') {
                    flushNow(inputEl.value || '');
                } else if (e.key === 'Escape') {
                    e.preventDefault();
                    e.stopPropagation();
                    if ((inputEl.value || '') !== '') {
                        inputEl.value = '';
                        syncClearUi(inputEl, inputEl._qbClearBtn);
                        flushNow('');
                    } else {
                        inputEl._qbCancelDebounce();
                    }
                }
            });
        },

        flushAndGetValue: function (inputEl) {
            if (!inputEl) return '';
            if (typeof inputEl._qbCancelDebounce === 'function') {
                inputEl._qbCancelDebounce();
            }
            return inputEl.value || '';
        },

        setSearchValue: function (inputEl, clearBtnEl, value, focusInput) {
            if (!inputEl) return;
            if (typeof inputEl._qbCancelDebounce === 'function') {
                inputEl._qbCancelDebounce();
            }
            inputEl.value = value || '';
            syncClearUi(inputEl, clearBtnEl || inputEl._qbClearBtn);
            if (focusInput && typeof inputEl.focus === 'function') {
                inputEl.focus();
            }
        },

        resetScroll: function (containerEl) {
            if (containerEl) {
                containerEl.scrollTop = 0;
            }
        },

        observeSentinel: function (containerEl, sentinelEl, dotNetRef) {
            if (!containerEl || !sentinelEl || !dotNetRef) {
                this.disconnectSentinel();
                return;
            }

            var sameElements = sentinelState.observer &&
                sentinelState.container === containerEl &&
                sentinelState.sentinel === sentinelEl;

            sentinelState.dotNetRef = dotNetRef;
            sentinelState.loading = false;

            if (!sameElements) {
                this.disconnectSentinel();
                sentinelState.container = containerEl;
                sentinelState.sentinel = sentinelEl;
                sentinelState.dotNetRef = dotNetRef;

                if (typeof IntersectionObserver === 'function') {
                    sentinelState.observer = new IntersectionObserver(function (entries) {
                        for (var i = 0; i < entries.length; i++) {
                            if (entries[i].isIntersecting) {
                                triggerLoad();
                                break;
                            }
                        }
                    }, {
                        root: containerEl,
                        rootMargin: '0px 0px 280px 0px',
                        threshold: 0
                    });
                    sentinelState.observer.observe(sentinelEl);
                }
            }

            if (sentinelState.rafId !== null && typeof cancelAnimationFrame === 'function') {
                cancelAnimationFrame(sentinelState.rafId);
                sentinelState.rafId = null;
            }
            if (typeof requestAnimationFrame === 'function') {
                sentinelState.rafId = requestAnimationFrame(function () {
                    sentinelState.rafId = null;
                    checkVisibleAndLoad();
                });
            }
        },

        disconnectSentinel: function () {
            if (sentinelState.rafId !== null && typeof cancelAnimationFrame === 'function') {
                cancelAnimationFrame(sentinelState.rafId);
                sentinelState.rafId = null;
            }
            if (sentinelState.observer) {
                try { sentinelState.observer.disconnect(); } catch (e) { }
                sentinelState.observer = null;
            }
            sentinelState.container = null;
            sentinelState.sentinel = null;
            sentinelState.loading = false;
        }
    };
})();
