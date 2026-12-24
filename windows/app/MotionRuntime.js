// Executed inside the offline, sandboxed srcdoc frame. The host passes
// data as a serialized argument, never as executable source.
async payload => {
    const {fields, edits, images} = JSON.parse(payload);
    const targets = [];
    const all = document.querySelectorAll('[data-param]');
    const rule = document.createElement('style');
    document.head.append(rule);
    rule.sheet.insertRule('*, *::before, *::after, :root {}');
    for (const [key, value] of Object.entries(fields)) {
        if (/^[\p{L}\p{N}_-]+$/u.test(key)) {
            rule.sheet.cssRules[0].style.setProperty('--' + key, value, 'important');
            document.documentElement.style.setProperty('--' + key, value);
        }
        for (const el of all) if (el.dataset.param === key) el.textContent = value;
    }
    const splitText = el => {
        let units = el.dataset.split === 'words' ? el.textContent.split(/(\s+)/) :
            Array.from(new Intl.Segmenter(undefined, {granularity: 'grapheme'}).segment(el.textContent), s => s.segment);
        const count = units.filter(part => part.trim()).length;
        let i = 0;
        el.replaceChildren();
        for (const unit of units) {
            if (!unit.trim()) { el.append(document.createTextNode(unit)); continue; }
            const span = document.createElement('span');
            span.className = 'dogsc-unit';
            span.style.setProperty('--i', String(i++));
            span.style.setProperty('--n', String(count));
            span.textContent = unit;
            el.append(span);
        }
        el.setAttribute('data-split-done', '');
    };
    for (const node of document.querySelectorAll('[data-split]')) splitText(node);
    if (typeof window.dogsc?.params === 'function') await window.dogsc.params(fields);

    function address(node) {
        if (node.id) return '#' + node.id;
        if (node.dataset.param) return 'param:' + node.dataset.param;
        if (node.dataset.name) return 'name:' + node.dataset.name;
        const steps = [];
        for (let n = node; n && n !== document.body; n = n.parentElement)
            steps.unshift(Array.prototype.indexOf.call(n.parentElement.children, n));
        return 'path:' + steps.join('.');
    }
    let background = null;
    for (const el of document.body.querySelectorAll('*')) {
        if (targets.length >= 240) break;
        if (el.closest('.dogsc-unit,script,style,template,meta,br,link') || (el.closest('svg') && el.localName !== 'svg')) continue;
        const css = getComputedStyle(el);
        if (css.display === 'none') continue;
        const painted = !['rgba(0, 0, 0, 0)', 'transparent'].includes(css.backgroundColor)
            || css.backgroundImage !== 'none' || css.boxShadow !== 'none' || ['Top','Right','Bottom','Left'].some(edge => parseFloat(css['border' + edge + 'Width']) > 0);
        const box = el.getBoundingClientRect();
        if (box.width >= innerWidth * .95 && box.height >= innerHeight * .95) {
            if (painted && !background) background = el;
            continue;
        }
        const ownText = [...el.childNodes].some(n => n.nodeType === Node.TEXT_NODE && n.textContent.trim());
        const plainText = el.hasAttribute('data-split') || el.hasAttribute('data-param') ||
            (ownText && !el.children.length);
        const drawing = ['img','svg','video','canvas'].includes(el.localName);
        if (!plainText && !ownText && !drawing && !el.id && !el.dataset.name && !(painted && el.children.length <= 1)) continue;
        targets.push({el, key: address(el), plainText});
    }
    targets.unshift({el:background || document.body, key:'background', plainText:false});
    const has = (object, key) => Object.prototype.hasOwnProperty.call(object, key);
    const color = s => typeof s === 'string' && /^#[\da-f]{6}([\da-f]{2})?$/i.test(s);
    for (const {el, key, plainText} of targets) {
        if (!has(edits, key)) continue;
        const e = edits[key], set = (name, value) => el.style.setProperty(name, String(value), 'important');
        if (plainText && typeof e.text === 'string') {
            el.textContent = e.text;
            if (el.hasAttribute('data-split')) splitText(el);
        }
        if (e.dx || e.dy) set('translate', e.dx + 'px ' + e.dy + 'px');
        if (e.scale !== 1) set('scale', e.scale);
        if (e.rotation) set('rotate', e.rotation + 'deg');
        if (e.opacity !== 1) set('opacity', e.opacity);
        if (e.hidden) {
            if (key === 'background') set('background', 'transparent');
            else set('visibility', 'hidden');
        }
        if (color(e.color)) set('color', e.color);
        if (e.fontFamily) set('font-family', JSON.stringify(e.fontFamily) + ', sans-serif');
        if (e.fontWeight != null) set('font-weight', e.fontWeight);
        if (e.radius != null) set('border-radius', e.radius + 'px');
        if (color(e.fill) && !e.hidden) {
            if (el.localName === 'svg') set('fill', e.fill);
            else { set('background-color', e.fill); set('background-image', 'none'); }
        }
        if (e.strokeWidth != null || color(e.strokeColor)) {
            const width = Math.max(0, e.strokeWidth ?? 2);
            const ink = color(e.strokeColor) ? e.strokeColor : 'currentColor';
            if (el.localName === 'svg') { set('stroke', ink); set('stroke-width', width); }
            else { set('outline', width + 'px solid ' + ink); set('outline-offset', -width + 'px'); }
        }
        if (e.imageId && has(images, e.imageId)) {
            const data = images[e.imageId];
            if (el.localName === 'img') el.src = data;
            else { set('background-image', 'url("' + data + '")'); set('background-size', 'cover'); set('background-position', 'center'); }
        }
    }
    await document.fonts.ready;
    await Promise.all([...document.images].map(image => image.decode().catch(() => {})));
    const hex = value => {
        const parts = value.match(/[\d.]+/g);
        if (!parts || parts.length < 3 || parts[3] === '0') return null;
        return '#' + parts.slice(0, 3).map(c => Math.round(+c).toString(16).padStart(2, '0')).join('').toUpperCase();
    };
    window.__foxElements = () => JSON.stringify(targets.map(({el, key, plainText}) => {
        const r = el.getBoundingClientRect(), style = getComputedStyle(el);
        return {key, name: (el.dataset.name || el.dataset.param || el.id || el.localName).slice(0,128),
            text: plainText ? el.textContent.slice(0, 4000) : null, color: hex(style.color),
            fill: hex(style.backgroundColor), bold: +style.fontWeight >= 600,
            ...(key === 'background' ? {left:0, top:0, width:innerWidth, height:innerHeight}
                : {left:r.left, top:r.top, width:r.width, height:r.height})};
    }));
    return true;
}
