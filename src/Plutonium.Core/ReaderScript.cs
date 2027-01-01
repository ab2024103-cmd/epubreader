namespace Plutonium.Core;

/// <summary>
/// JavaScript injected at the end of every rendered chapter. It:
///  • wraps persisted highlights in &lt;mark&gt; elements (locating them by
///    quote + surrounding context, across text nodes),
///  • reports the current selection to the host (for the highlight bar),
///  • reports scroll position (throttled) so the host can save progress and
///    update the page counter,
///  • forwards keyboard shortcuts and chapter-boundary wheel gestures,
///  • intercepts link clicks and posts them to the host,
///  • provides an image lightbox with wheel-zoom and drag-pan,
///  • exposes window.plutonium.{scrollToFraction, scrollToFragment,
///    scrollToText, nextPage, prevPage} for the host to drive.
/// The token __PLUTONIUM_CONFIG__ is replaced with a JSON blob by the renderer.
/// </summary>
public static class ReaderScript
{
    public const string Script = """
<script>
(function () {
  'use strict';
  var CONFIG = __PLUTONIUM_CONFIG__;
  function post(msg) {
    if (window.chrome && window.chrome.webview) { window.chrome.webview.postMessage(msg); }
  }
  function isLightboxNode(node) {
    var el = node && node.nodeType === 1 ? node : (node ? node.parentElement : null);
    return !!(el && el.closest && el.closest('#plutonium-lightbox'));
  }
  function collectTextNodes() {
    var nodes = [];
    var walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, {
      acceptNode: function (n) {
        if (!n.nodeValue || !n.nodeValue.trim()) { return NodeFilter.FILTER_REJECT; }
        var p = n.parentElement;
        if (!p) { return NodeFilter.FILTER_REJECT; }
        var tag = p.tagName;
        if (tag === 'SCRIPT' || tag === 'STYLE' || tag === 'TEXTAREA') { return NodeFilter.FILTER_REJECT; }
        if (p.closest && p.closest('#plutonium-lightbox')) { return NodeFilter.FILTER_REJECT; }
        return NodeFilter.FILTER_ACCEPT;
      }
    });
    var cur;
    while ((cur = walker.nextNode())) { nodes.push(cur); }
    return nodes;
  }
  function buildFullText(nodes) {
    var text = '', starts = [];
    for (var i = 0; i < nodes.length; i++) {
      starts.push(text.length);
      text += nodes[i].nodeValue;
    }
    return { text: text, starts: starts };
  }
  // Wrap [start, start+length) of the concatenated text in a <mark>.
  // Returns the mark element or null.
  function wrapRange(nodes, starts, fullText, start, length, attrs) {
    var end = start + length;
    var segments = [];
    for (var i = 0; i < nodes.length; i++) {
      var nodeStart = starts[i];
      var nodeEnd = nodeStart + nodes[i].nodeValue.length;
      if (nodeEnd <= start || nodeStart >= end) { continue; }
      segments.push({
        node: nodes[i],
        from: Math.max(0, start - nodeStart),
        to: Math.min(nodes[i].nodeValue.length, end - nodeStart)
      });
    }
    if (!segments.length) { return null; }
    var firstMark = null;
    for (var s = segments.length - 1; s >= 0; s--) {
      var seg = segments[s];
      var node = seg.node;
      if (!node.parentNode) { continue; }
      var tail = node.splitText(seg.to);
      var mid = node.splitText(seg.from);
      var mark = document.createElement('mark');
      mark.className = attrs.className || 'plutonium-hl';
      if (attrs.id) { mark.setAttribute('data-plutonium-id', attrs.id); }
      if (attrs.color) { mark.style.backgroundColor = attrs.color; }
      mark.appendChild(mid.cloneNode(true));
      node.parentNode.replaceChild(mark, mid);
      if (!tail || tail.nodeValue === '') { /* empty tail left behind is harmless */ }
      firstMark = mark;
    }
    return firstMark;
  }
  function findQuoteRange(fullText, quote, prefix, suffix) {
    if (!quote) { return null; }
    var candidates = [];
    if (prefix || suffix) { candidates.push((prefix || '') + quote + (suffix || '')); }
    candidates.push(quote);
    for (var c = 0; c < candidates.length; c++) {
      var idx = fullText.indexOf(candidates[c]);
      if (idx >= 0) {
        var qStart = idx + (candidates[c].indexOf(quote));
        // The search string may not be a simple concatenation position if
        // prefix is empty; compute quote offset directly:
        if (prefix && candidates[c].startsWith(prefix)) { qStart = idx + prefix.length; }
        else if (!prefix) { qStart = idx; }
        return { start: qStart, length: quote.length };
      }
    }
    return null;
  }
  function applyHighlight(hl) {
    var nodes = collectTextNodes();
    var built = buildFullText(nodes);
    var range = findQuoteRange(built.text, hl.quote, hl.prefix || '', hl.suffix || '');
    if (!range) { return; }
    wrapRange(nodes, built.starts, built.text, range.start, range.length, {
      id: hl.id, color: hl.color, className: 'plutonium-hl'
    });
  }
  function applyAllHighlights() {
    var list = (CONFIG && CONFIG.highlights) || [];
    for (var i = 0; i < list.length; i++) { applyHighlight(list[i]); }
  }
  function globalOffsetOf(node, offset) {
    var nodes = collectTextNodes();
    var built = buildFullText(nodes);
    for (var i = 0; i < nodes.length; i++) {
      if (nodes[i] === node) { return built.starts[i] + offset; }
      if ((nodes[i].compareDocumentPosition(node) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0) {
        return built.starts[i] + nodes[i].nodeValue.length + offset;
      }
    }
    return -1;
  }
  function reportSelection() {
    var sel = window.getSelection();
    if (!sel || sel.isCollapsed || sel.rangeCount === 0) { return; }
    var range = sel.getRangeAt(0);
    if (!document.body.contains(range.startContainer)) { return; }
    var quote = range.toString();
    if (!quote || !quote.trim()) { return; }
    var start = globalOffsetOf(range.startContainer, range.startOffset);
    var nodes = collectTextNodes();
    var built = buildFullText(nodes);
    var prefix = '', suffix = '';
    if (start >= 0) {
      prefix = built.text.slice(Math.max(0, start - 60), start);
      suffix = built.text.slice(start + quote.length, start + quote.length + 60);
    }
    post({ type: 'selection', text: quote, prefix: prefix, suffix: suffix });
  }
  var selTimer = null;
  document.addEventListener('mouseup', function () {
    clearTimeout(selTimer);
    selTimer = setTimeout(reportSelection, 30);
  });
  document.addEventListener('keyup', function () {
    clearTimeout(selTimer);
    selTimer = setTimeout(reportSelection, 30);
  });
  document.addEventListener('click', function (ev) {
    var mark = ev.target.closest ? ev.target.closest('mark.plutonium-hl') : null;
    if (mark) {
      post({ type: 'highlightClick', id: mark.getAttribute('data-plutonium-id') });
      return;
    }
    var a = ev.target.closest ? ev.target.closest('a') : null;
    if (a) {
      ev.preventDefault();
      var href = a.getAttribute('data-plutonium-link') || a.getAttribute('href') || '';
      if (href) { post({ type: 'link', href: href }); }
    }
  });
  // --- scroll reporting ---------------------------------------------------
  var scrollTimer = null;
  function reportScroll() {
    var el = document.documentElement;
    var max = Math.max(1, el.scrollHeight - el.clientHeight);
    post({
      type: 'scroll',
      scrollTop: el.scrollTop,
      scrollHeight: el.scrollHeight,
      clientHeight: el.clientHeight,
      fraction: Math.min(1, Math.max(0, el.scrollTop / max))
    });
  }
  window.addEventListener('scroll', function () {
    if (scrollTimer) { return; }
    scrollTimer = setTimeout(function () { scrollTimer = null; reportScroll(); }, 150);
  }, { passive: true });
  // --- wheel: turn chapter at boundaries ----------------------------------
  document.addEventListener('wheel', function (ev) {
    var el = document.documentElement;
    var atBottom = el.scrollTop + el.clientHeight >= el.scrollHeight - 4;
    var atTop = el.scrollTop <= 0;
    if (atBottom && ev.deltaY > 0) { post({ type: 'nextChapter' }); }
    else if (atTop && ev.deltaY < 0) { post({ type: 'prevChapter' }); }
  }, { passive: true });
  // --- keyboard forwarding --------------------------------------------------
  document.addEventListener('keydown', function (ev) {
    if (ev.key === 'Escape' && document.getElementById('plutonium-lightbox')) { closeLightbox(); ev.preventDefault(); return; }
    var handled = (ev.ctrlKey || ev.metaKey) ||
      ev.key === 'ArrowRight' || ev.key === 'ArrowDown' || ev.key === 'ArrowLeft' ||
      ev.key === 'ArrowUp' || ev.key === 'PageDown' || ev.key === 'PageUp' ||
      ev.key === ' ' || ev.key === 'Home' || ev.key === 'End';
    if (!handled) { return; }
    // Don't steal keys while the user is interacting with the lightbox.
    if (document.getElementById('plutonium-lightbox') && ev.key === 'Escape') { closeLightbox(); return; }
    ev.preventDefault();
    post({ type: 'key', key: ev.key, ctrl: ev.ctrlKey, shift: ev.shiftKey, alt: ev.altKey });
  });
  // --- image lightbox -------------------------------------------------------
  var lb = null, lbImg = null, scale = 1, tx = 0, ty = 0, dragging = false, lx = 0, ly = 0;
  function applyLbTransform() {
    if (lbImg) { lbImg.style.transform = 'translate(' + tx + 'px,' + ty + 'px) scale(' + scale + ')'; }
  }
  function closeLightbox() {
    if (lb && lb.parentNode) { lb.parentNode.removeChild(lb); }
    lb = null; lbImg = null; scale = 1; tx = 0; ty = 0;
  }
  function openLightbox(img) {
    closeLightbox();
    scale = 1; tx = 0; ty = 0;
    lb = document.createElement('div');
    lb.id = 'plutonium-lightbox';
    lb.style.cssText = 'position:fixed;inset:0;background:rgba(0,0,0,0.92);z-index:99999;overflow:hidden;cursor:zoom-out;display:flex;align-items:center;justify-content:center;';
    lbImg = document.createElement('img');
    lbImg.src = img.src;
    lbImg.style.cssText = 'max-width:100%;max-height:100%;transition:transform 0.05s;cursor:grab;';
    lb.appendChild(lbImg);
    document.body.appendChild(lb);
    lb.addEventListener('click', function (ev) { if (ev.target === lb) { closeLightbox(); } });
    lbImg.addEventListener('mousedown', function (ev) {
      dragging = true; lx = ev.clientX - tx; ly = ev.clientY - ty;
      lbImg.style.cursor = 'grabbing'; ev.preventDefault();
    });
    window.addEventListener('mousemove', function (ev) {
      if (!dragging || !lb) { return; }
      tx = ev.clientX - lx; ty = ev.clientY - ly; applyLbTransform();
    });
    window.addEventListener('mouseup', function () { dragging = false; if (lbImg) { lbImg.style.cursor = 'grab'; } });
    lb.addEventListener('wheel', function (ev) {
      ev.preventDefault();
      scale = Math.min(8, Math.max(0.1, scale * (ev.deltaY < 0 ? 1.15 : 0.87)));
      applyLbTransform();
    }, { passive: false });
  }
  document.addEventListener('click', function (ev) {
    var img = ev.target.closest ? ev.target.closest('img') : null;
    if (img && !isLightboxNode(img) && !img.closest('mark')) { openLightbox(img); }
  });
  // --- host-callable API ------------------------------------------------------
  window.plutonium = {
    scrollToFraction: function (f) {
      var el = document.documentElement;
      var max = Math.max(0, el.scrollHeight - el.clientHeight);
      el.scrollTop = max * Math.min(1, Math.max(0, f));
      reportScroll();
    },
    scrollToFragment: function (id) {
      var t = document.getElementById(id);
      if (t) { if (t.scrollIntoView) { t.scrollIntoView({ block: 'start' }); } reportScroll(); return true; }
      return false;
    },
    scrollToText: function (needle) {
      if (!needle) { return false; }
      var nodes = collectTextNodes();
      var built = buildFullText(nodes);
      var idx = built.text.indexOf(needle);
      if (idx < 0) {
        var shorter = needle.split(/\s+/).slice(0, 6).join(' ');
        idx = built.text.indexOf(shorter);
        if (idx < 0) { return false; }
        needle = shorter;
      }
      var mark = wrapRange(nodes, built.starts, built.text, idx, needle.length, { id: 'find', color: 'rgba(255,165,0,0.55)', className: 'plutonium-find' });
      if (mark) {
        if (mark.scrollIntoView) { mark.scrollIntoView({ block: 'center' }); }
        setTimeout(function () {
          var p = mark.parentNode;
          if (p) { p.replaceChild(document.createTextNode(mark.textContent), mark); p.normalize(); }
        }, 2500);
        return true;
      }
      return false;
    },
    nextPage: function () {
      var el = document.documentElement;
      el.scrollBy({ top: el.clientHeight * 0.9, behavior: 'smooth' });
      setTimeout(reportScroll, 200);
    },
    prevPage: function () {
      var el = document.documentElement;
      el.scrollBy({ top: -el.clientHeight * 0.9, behavior: 'smooth' });
      setTimeout(reportScroll, 200);
    },
    applyHighlights: function () { applyAllHighlights(); }
  };
  // --- init -------------------------------------------------------------------
  applyAllHighlights();
  if (document.readyState === 'complete') { reportScroll(); }
  else { window.addEventListener('load', reportScroll); }
  post({ type: 'ready' });
})();
</script>
""";
}
