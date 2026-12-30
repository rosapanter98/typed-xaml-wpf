import { copyFileSync, mkdirSync, readFileSync, statSync, writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import Slugger from 'github-slugger'
import MarkdownIt from 'markdown-it'
import { parse } from 'parse5'

const [sourceArgument, outputArgument] = process.argv.slice(2)
if (!sourceArgument || !outputArgument) {
  throw new Error('Usage: node docs/site/build.mjs <repository root> <fresh output directory>')
}

const source = resolve(sourceArgument)
const output = resolve(outputArgument)
const repository = 'https://github.com/rosapanter98/typed-xaml-wpf'
const blob = repository + '/blob/main/'
const site = 'https://rosapanter98.github.io/typed-xaml-wpf/'
const gallery = [
  'gallery.css', 'gallery.js', 'compile-error.png', 'social-preview.png', 'favicon.png', 'guide.css',
  'vsix-showcase.jpg'
]
const tutorials = [
  { source: 'docs/Upgrade3.md', file: 'upgrade-3.html', label: 'Upgrade to 3.10',
    description: 'Check computed properties, use generic controls, verify interactions and page large WPF grids with TypedXaml.Wpf 3.10.' },
  { source: 'docs/Upgrade2.md', file: 'upgrade-2.html', label: 'Upgrade to 2.0',
    description: 'Preview compact XAML conflicts, keep 1.x defaults or opt out of individual shortcuts in a WPF project.' },
  { source: 'docs/ResponsiveForms.md', file: 'forms.html', label: 'Responsive forms',
    description: 'Build adaptive WPF forms with MinColumnWidth, StackBelow, inline labels, validation summaries and button shortcuts.' },
  { source: 'docs/Collections25.md', file: 'collections.html', label: 'Collection views',
    description: 'Search, filter, sort, and group WPF ListBox, ListView, and DataGrid collections with compile-time checked paths and column formats.' },
  { source: 'docs/GridEditing.md', file: 'grid-editing.html', label: 'DataGrid editing',
    description: 'Edit formatted numbers and nested values, bind lookup lists, summarize filtered rows and save WPF DataGrid layouts.' },
  { source: 'docs/LargeData.md', file: 'large-data.html', label: 'Paged grids and live data',
    description: 'Keep a bounded set of rows in a WPF DataGrid, search a remote result and publish coherent updates to a dashboard.' },
  { source: 'docs/GridPaste.md', file: 'grid-paste.html', label: 'Paste cells',
    description: 'Validate a rectangular paste and commit the proposed cells together in a WPF application.' },
  { source: 'docs/Details25.md', file: 'details.html', label: 'Selection & conditions',
    description: 'Show the selected row with DetailOf and apply inline conditional setters with When.' },
  { source: 'docs/Controls.md', file: 'controls.html', label: 'Controls overview',
    description: 'Install the optional TypedXaml.Wpf.Controls package for model-driven forms, editors, dialogs, notifications, and scoped themes.' },
  { source: 'docs/InputControls.md', file: 'inputs.html', label: 'Input controls',
    description: 'Infer typed WPF input editors from model paths and data annotations with Field and PropertyGrid.' },
  { source: 'docs/Specialized.md', file: 'specialized.html', label: 'Specialized editors',
    description: 'Use DateTimePicker, TimeSpanBox, MaskedTextBox, range, and color editors from TypedXaml.Wpf.Controls.' },
  { source: 'docs/Feedback.md', file: 'feedback.html', label: 'Dialogs & notifications',
    description: 'Add StatusBadge, InfoBar, NotificationHost, and dialogs from TypedXaml.Wpf.Controls.' },
  { source: 'docs/AsyncState.md', file: 'async-state.html', label: 'Loading & error states',
    description: 'Show loading progress, error messages, and retry actions directly on a WPF Grid.' },
  { source: 'docs/Layout.md', file: 'layout.html', label: 'Responsive layout',
    description: 'Wrap items automatically with ResponsiveWrapPanel and hide secondary controls with HideBelow.' },
  { source: 'docs/EditorCompatibility.md', file: 'compact-settings.html', label: 'Visual Studio settings',
    description: 'Use Quick Actions in Visual Studio 2026 to review and undo compact XAML settings.' },
  { source: 'docs/Components.md', file: 'components.html', label: 'WPF components',
    description: 'Generate WPF dependency properties, attached properties and view templates in the application assembly.' },
  { source: 'docs/ControlFlow.md', file: 'control-flow.html', label: 'Conditional and repeated content',
    description: 'Conditional tx:Load, tx:If / tx:Else, tx:Switch, type-switching tx:Match / tx:When, tx:Await, and tx:For with WPF template name scopes.' },
  { source: 'docs/StronglyTypedBindings.md', file: 'strongly-typed-bindings-wpf.html', label: 'Strongly typed bindings in WPF',
    description: 'Catch a misspelled WPF binding path with TX0215 and fix it before launching the window.' },
  { source: 'docs/DataType.md', file: 'x-datatype-wpf.html', label: 'Using x:DataType in WPF',
    description: 'Choose between tx:Scope.DataType, x:DataType and DataContext when declaring the type of a WPF view.' },
  { source: 'docs/CompiledBindings.md', file: 'wpf-compiled-bindings.html', label: 'Compiled vs. ordinary bindings',
    description: 'Compare WPF Binding and tx:Bind in a two-way text editor, including change notifications and update timing.' },
  { source: 'docs/InlineConverters.md', file: 'wpf-inline-converters.html', label: 'Inline expressions and converters',
    description: 'Replace a WPF converter resource with a typed expression and decide when to keep IValueConverter.' },
  { source: 'docs/SimplerXaml.md', file: 'simplify-wpf-xaml.html', label: 'Simpler WPF layouts',
    description: 'Shorten a WPF Grid with compact rows, columns and cell spans while keeping standard WPF controls.' },
  { source: 'docs/AvaloniaStyle.md', file: 'avalonia-style-wpf.html', label: 'Avalonia-style features in WPF',
    description: 'Add spacing, placeholder text and focus selection to stock WPF controls with Typed XAML.' },
]
const guides = [
  { source: 'docs/Forms.md', file: 'editing-forms.html', label: 'Editing and validation',
    description: 'Edit a draft, validate fields and control when changes are saved.' },
  { source: 'docs/Quickstart.md', file: 'getting-started.html', label: 'NuGet quickstart',
    description: 'Install the stable TypedXaml.Wpf package and check your first WPF binding at build time.' },
  { source: 'docs/CheckoutView.md', file: 'checkout.html', label: 'Annotated view',
    description: 'Run a complete WPF window with typed search, compact layout, inline templates and row commands.' },
  { source: 'docs/README.md', file: 'syntax.html', label: 'Syntax index',
    description: 'Find Typed XAML for WPF examples by task, from editing and validation to templates and commands.' },
  { source: 'docs/NativeDevelopment.md', file: 'setup.html', label: 'Local package setup',
    description: 'Install a locally built Typed XAML package and enable typed bindings for one WPF view.',
    section: 'Try a locally built package' },
  { source: 'docs/SimpleXaml.md', file: 'xaml.html', label: 'XAML reference',
    description: 'Examples of typed WPF bindings, inline expressions, layout shorthand, and typed resources.' },
  { source: 'docs/WpfCompatibility.md', file: 'compatibility.html', label: 'WPF compatibility',
    description: 'Typed XAML coverage for WPF templates, styles, DataGrid columns, resources, and binding sources.' },
  { source: 'docs/Diagnostics.md', file: 'diagnostics.html', label: 'Diagnostics',
    description: 'Look up a Typed XAML build diagnostic and see how to correct it in WPF.' },
  { source: 'docs/BindingProfiler.md', file: 'binding-profiler.html', label: 'Binding profiler',
    description: 'Measure notifications, evaluations, writes and failures at authored WPF binding sites in a Debug build.' },
  { source: 'docs/ExpressionHotReload.md', file: 'expression-hot-reload.html', label: 'Expression Hot Reload',
    description: 'Try a saved expression edit in a running WPF app using the experimental .NET watch driver.' },
  { source: 'docs/Migration.md', file: 'migration.html', label: 'Migration',
    description: 'Audit WPF bindings and template performance (--perf), introduce Typed XAML one page at a time, or remove the package and keep your views.' },
  { source: 'docs/SourceGen.md', file: 'sourcegen.html', label: 'Retired backends',
    description: 'Find the last versions that supported SourceGen and Visual Basic.' },
  { source: 'docs/BindingComparison.md', file: 'comparison.html', label: 'Binding library comparison',
    description: 'Compare Typed XAML for WPF, CompiledBindings, and QuickConverter.' },
]

// Lightweight zero-dependency highlighter for XAML/XML, C#, PowerShell, and JSON.
function escapeHtml(text) {
  return text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')
}

function highlightXml(code) {
  const token = /<!--[\s\S]*?-->|<\/?[\w:.-]+|\s+[\w:.-]+(?==)|="[^"]*"|='[^']*'|\/?>/g
  let out = ''
  let last = 0
  for (const m of code.matchAll(token)) {
    if (m.index > last) out += escapeHtml(code.slice(last, m.index))
    const raw = m[0]
    if (raw.startsWith('<!--')) {
      out += `<span class="hl-comment">${escapeHtml(raw)}</span>`
    } else if (raw.startsWith('<') || raw === '>' || raw === '/>') {
      out += `<span class="hl-tag">${escapeHtml(raw)}</span>`
    } else if (raw.startsWith('=')) {
      const val = raw.slice(1)
      const isMarkup = /^["']\s*\{/.test(val)
      out += `=<span class="${isMarkup ? 'hl-type' : 'hl-value'}">${escapeHtml(val)}</span>`
    } else {
      const lead = raw.match(/^\s+/)[0]
      const name = raw.slice(lead.length)
      out += `${lead}<span class="hl-attr">${escapeHtml(name)}</span>`
    }
    last = m.index + raw.length
  }
  if (last < code.length) out += escapeHtml(code.slice(last))
  return out
}

const csKeywords = new Set([
  'abstract', 'as', 'async', 'await', 'base', 'bool', 'break', 'byte', 'case', 'catch',
  'char', 'class', 'const', 'continue', 'decimal', 'default', 'delegate', 'do', 'double',
  'else', 'enum', 'event', 'explicit', 'extern', 'false', 'finally', 'float', 'for',
  'foreach', 'get', 'if', 'implicit', 'in', 'init', 'int', 'interface', 'internal', 'is',
  'lock', 'long', 'nameof', 'namespace', 'new', 'not', 'null', 'object', 'operator', 'or',
  'out', 'override', 'params', 'partial', 'private', 'protected', 'public', 'readonly',
  'record', 'ref', 'required', 'return', 'sealed', 'set', 'short', 'sizeof', 'static',
  'string', 'struct', 'switch', 'this', 'throw', 'true', 'try', 'typeof', 'uint', 'ulong',
  'using', 'value', 'var', 'virtual', 'void', 'when', 'where', 'while', 'with', 'yield',
])

function highlightCSharp(code) {
  const token = /\/\/[^\n]*|\/\*[\s\S]*?\*\/|\$@"(?:""|[^"])*"|@"(?:""|[^"])*"|\$?"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|\b\d+(?:\.\d+)?[fFdDmMuUlL]*\b|\b[A-Za-z_]\w*\b/g
  let out = ''
  let last = 0
  for (const m of code.matchAll(token)) {
    if (m.index > last) out += escapeHtml(code.slice(last, m.index))
    const raw = m[0]
    if (raw.startsWith('//') || raw.startsWith('/*')) {
      out += `<span class="hl-comment">${escapeHtml(raw)}</span>`
    } else if (raw.startsWith('"') || raw.startsWith('$') || raw.startsWith('@') || raw.startsWith("'")) {
      out += `<span class="hl-value">${escapeHtml(raw)}</span>`
    } else if (/^\d/.test(raw)) {
      out += `<span class="hl-number">${escapeHtml(raw)}</span>`
    } else if (csKeywords.has(raw)) {
      out += `<span class="hl-keyword">${escapeHtml(raw)}</span>`
    } else if (/^[A-Z]/.test(raw)) {
      out += `<span class="hl-type">${escapeHtml(raw)}</span>`
    } else {
      out += escapeHtml(raw)
    }
    last = m.index + raw.length
  }
  if (last < code.length) out += escapeHtml(code.slice(last))
  return out
}

function highlightShell(code) {
  const token = /#[^\n]*|"(?:\\.|[^"\\\n])*"|'[^'\n]*'|\$[A-Za-z_]\w*|--?[A-Za-z][\w-]*|\b(?:dotnet|pwsh|git|Set-Location|Join-Path|Select-Object|ConvertFrom-Json|if|throw)\b/g
  let out = ''
  let last = 0
  for (const m of code.matchAll(token)) {
    if (m.index > last) out += escapeHtml(code.slice(last, m.index))
    const raw = m[0]
    if (raw.startsWith('#')) {
      out += `<span class="hl-comment">${escapeHtml(raw)}</span>`
    } else if (raw.startsWith('"') || raw.startsWith("'")) {
      out += `<span class="hl-value">${escapeHtml(raw)}</span>`
    } else if (raw.startsWith('$')) {
      out += `<span class="hl-type">${escapeHtml(raw)}</span>`
    } else if (raw.startsWith('-')) {
      out += `<span class="hl-attr">${escapeHtml(raw)}</span>`
    } else {
      out += `<span class="hl-keyword">${escapeHtml(raw)}</span>`
    }
    last = m.index + raw.length
  }
  if (last < code.length) out += escapeHtml(code.slice(last))
  return out
}

function highlightJson(code) {
  const token = /"(?:\\.|[^"\\\n])*"(?=\s*:)|"(?:\\.|[^"\\\n])*"|\b(?:true|false|null)\b|-?\b\d+(?:\.\d+)?\b/g
  let out = ''
  let last = 0
  for (const m of code.matchAll(token)) {
    if (m.index > last) out += escapeHtml(code.slice(last, m.index))
    const raw = m[0]
    if (raw.startsWith('"')) {
      const isKey = code.slice(m.index + raw.length).match(/^\s*:/)
      out += `<span class="${isKey ? 'hl-attr' : 'hl-value'}">${escapeHtml(raw)}</span>`
    } else if (/^-?\d/.test(raw)) {
      out += `<span class="hl-number">${escapeHtml(raw)}</span>`
    } else {
      out += `<span class="hl-keyword">${escapeHtml(raw)}</span>`
    }
    last = m.index + raw.length
  }
  if (last < code.length) out += escapeHtml(code.slice(last))
  return out
}

function highlightCode(code, lang) {
  const key = (lang || '').trim().toLowerCase()
  if (key === 'xml' || key === 'xaml' || key === 'html') return highlightXml(code)
  if (key === 'csharp' || key === 'cs' || key === 'c#') return highlightCSharp(code)
  if (key === 'powershell' || key === 'pwsh' || key === 'ps1' || key === 'sh' || key === 'bash') return highlightShell(code)
  if (key === 'json') return highlightJson(code)
  return escapeHtml(code)
}

// The checked-in guides use native details/summary for collapsible examples.
const markdown = new MarkdownIt({ html: true, highlight: highlightCode })
const escape = markdown.utils.escapeHtml
const rendered = [...guides, ...tutorials].map(guide => {
  let tokens = markdown.parse(readFileSync(join(source, guide.source), 'utf8'), {})
  if (guide.section) {
    const start = tokens.findIndex((token, i) => token.tag === 'h2' && token.nesting === 1 &&
      tokens[i + 1].content === guide.section)
    if (start < 0) throw new Error(`Missing ${guide.section} in ${guide.source}`)
    const end = tokens.findIndex((token, i) => i > start && token.tag === 'h2' && token.nesting === 1)
    tokens = tokens.slice(start, end < 0 ? undefined : end)
    for (const token of tokens) {
      if (/^h[2-6]$/.test(token.tag)) token.tag = 'h' + (Number(token.tag[1]) - 1)
    }
  }

  const anchors = new Slugger()
  const headings = new Set()
  let title
  for (const [index, token] of tokens.entries()) {
    if (token.type !== 'heading_open') continue
    const label = tokens[index + 1].children.map(child =>
      child.type === 'text' || child.type === 'code_inline' ? child.content : '').join('')
    const id = anchors.slug(label)
    token.attrSet('id', id)
    headings.add(id)
    if (token.tag === 'h1') {
      if (title) throw new Error(`Multiple main headings in ${guide.source}`)
      title = { label, id }
      token.attrSet('tabindex', '-1')
    }
  }
  if (!title) throw new Error(`Missing main heading in ${guide.source}`)
  return { ...guide, tokens, title, headings }
})
const bySource = new Map(rendered.map(page => [page.source, page]))

function guideLink(link, page) {
  const repositoryLink = link.startsWith(blob)
  if (!repositoryLink && (/^[a-z][a-z\d+.-]*:|^\/\//i.test(link))) return link

  const parts = new URL(link, `https://checkout.invalid/${page.source}`)
  const path = decodeURIComponent(repositoryLink ? parts.pathname.slice(new URL(blob).pathname.length)
    : parts.pathname.slice(1))
  const target = bySource.get(path)
  const fragment = decodeURIComponent(parts.hash.slice(1))
  if (target && (!target.section || !fragment || target.headings.has(fragment))) {
    return (target === page && link.startsWith('#') ? '' : target.file) + parts.search + parts.hash
  }

  const encodedPath = path.split('/').map(encodeURIComponent).join('/')
  const kind = statSync(join(source, path)).isDirectory() ? 'tree' : 'blob'
  return `${repository}/${kind}/main/${encodedPath}${parts.search}${parts.hash}`
}

markdown.renderer.rules.link_open = (tokens, index, options, page, renderer) => {
  const token = tokens[index]
  token.attrSet('href', guideLink(token.attrGet('href'), page))
  return renderer.renderToken(tokens, index, options)
}

markdown.renderer.rules.table_open = () => '<div class="guide-table" tabindex="0" role="region" aria-label="Table"><table>\n'
markdown.renderer.rules.table_close = () => '</table></div>\n'
markdown.renderer.rules.th_open = (tokens, index, options, page, renderer) => {
  tokens[index].attrSet('scope', 'col')
  return renderer.renderToken(tokens, index, options)
}

const sidebarGroups = [
  { heading: 'Overview', files: ['index.html', 'getting-started.html', 'checkout.html', 'migration.html'] },
  { heading: 'Reference', files: ['syntax.html', 'xaml.html', 'diagnostics.html', 'binding-profiler.html', 'expression-hot-reload.html', 'compatibility.html', 'comparison.html'] },
  { heading: 'Controls', collapsible: true, files: ['controls.html', 'inputs.html', 'specialized.html', 'layout.html', 'feedback.html'] },
  { heading: 'Data and editing', collapsible: true, files: ['editing-forms.html', 'grid-editing.html', 'grid-paste.html', 'collections.html', 'details.html', 'async-state.html'] },
  { heading: 'Upgrades & Components', collapsible: true, files: ['upgrade-3.html', 'upgrade-2.html', 'forms.html', 'components.html', 'control-flow.html', 'compact-settings.html'] },
  {
    heading: 'Guides',
    collapsible: true,
    files: [
      'strongly-typed-bindings-wpf.html',
      'x-datatype-wpf.html',
      'wpf-compiled-bindings.html',
      'wpf-inline-converters.html',
      'simplify-wpf-xaml.html',
      'avalonia-style-wpf.html',
    ],
  },
]
const pageLabels = new Map([
  ['index.html', 'Home'],
  ...guides.map(item => [item.file, item.label]),
  ...tutorials.map(item => [item.file, item.label]),
  ['getting-started.html', 'Quickstart'],
  ['comparison.html', 'Binding comparison'],
])

function renderSidebar(currentFile) {
  return sidebarGroups.map(group => {
    const items = group.files.map(file =>
      `<li><a href="${file}"${file === currentFile ? ' aria-current="page"' : ''}>${escape(pageLabels.get(file))}</a></li>`
    ).join('\n          ')
    if (group.collapsible) {
      const open = group.files.includes(currentFile) ? ' open' : ''
      return `<details class="sidebar-group"${open}>
        <summary>${escape(group.heading)}</summary>
        <ul>
          ${items}
        </ul>
      </details>`
    }
    return `<section class="sidebar-group">
        <h2>${escape(group.heading)}</h2>
        <ul>
          ${items}
        </ul>
      </section>`
  }).join('\n      ')
}

function document(page) {
  const sidebar = renderSidebar(page.file)
  return `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>${escape(page.title.label)} | TypedXaml.Wpf</title>
  <meta name="description" content="${escape(page.description)}">
  <link rel="canonical" href="${site}${page.file}">
  <link rel="icon" type="image/png" href="favicon.png">
  <meta property="og:type" content="article">
  <meta property="og:site_name" content="TypedXaml.Wpf">
  <meta property="og:title" content="${escape(page.title.label)} | TypedXaml.Wpf">
  <meta property="og:description" content="${escape(page.description)}">
  <meta property="og:url" content="${site}${page.file}">
  <meta property="og:image" content="${site}social-preview.png">
  <meta name="twitter:card" content="summary_large_image">
  <script>try{var t=localStorage.getItem('tx-theme');if(t==='dark'||t==='light')document.documentElement.dataset.theme=t;}catch{}</script>
  <link rel="stylesheet" href="gallery.css">
  <link rel="stylesheet" href="guide.css">
  <script src="gallery.js" defer></script>
</head>
<body class="guide">
  <a class="skip-link" href="#${escape(page.title.id)}">Skip to guide</a>
  <header class="site-header">
    <div class="wrap">
      <nav class="top-nav" aria-label="Project">
        <a class="brand" href="index.html"><img src="favicon.png" width="24" height="24" alt="">TypedXaml.Wpf</a>
        <div class="top-links">
          <a href="https://www.nuget.org/packages/TypedXaml.Wpf">NuGet</a>
          <a href="https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf">VS Extension</a>
          <a href="${repository}">GitHub</a>
          <button type="button" class="theme-toggle" id="theme-toggle" hidden>Dark</button>
        </div>
      </nav>
    </div>
  </header>
  <div class="wrap guide-shell">
    <aside class="sidebar" aria-label="Documentation">
      ${sidebar}
    </aside>
    <main class="guide-main">
      <article>
${markdown.renderer.render(page.tokens, markdown.options, page)}      </article>
    </main>
  </div>
  <footer class="site-footer">
    <div class="wrap footer-inner">
      <span>TypedXaml.Wpf · MIT License</span>
      <div class="footer-links">
        <a href="llms.txt">llms.txt</a>
        <a href="https://www.nuget.org/packages/TypedXaml.Wpf">NuGet</a>
        <a href="https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf">VS Extension</a>
        <a href="${repository}">GitHub</a>
      </div>
    </div>
  </footer>
</body>
</html>
`
}

function inspectHtml(html, name) {
  const ids = new Set()
  const links = []
  function visit(node) {
    for (const { name: attribute, value } of node.attrs ?? []) {
      if (attribute === 'id') {
        if (ids.has(value)) throw new Error(`Duplicate id ${value} in ${name}`)
        ids.add(value)
      }
      if (attribute === 'href' || attribute === 'src') links.push(value)
    }
    for (const child of node.childNodes ?? []) visit(child)
  }
  visit(parse(html))
  return { ids, links }
}

const pages = new Map(rendered.map(page => [page.file, document(page)]))
const galleryRoot = join(source, 'docs/site')
const indexTemplate = readFileSync(join(galleryRoot, 'index.html'), 'utf8')
if (!indexTemplate.includes('<!-- SIDEBAR -->')) {
  throw new Error('Missing <!-- SIDEBAR --> placeholder in docs/site/index.html')
}
pages.set('index.html', indexTemplate.replace('<!-- SIDEBAR -->', renderSidebar('index.html')))
const html = new Map(pages)
const inspected = new Map([...html].map(([name, body]) => [name, inspectHtml(body, name)]))
const assets = new Set([...gallery, ...pages.keys(), 'llms.txt', 'robots.txt', 'sitemap.xml'])
const sitePath = new URL(site).pathname
function checkPagesLinks(name, links, base) {
  for (const link of links) {
    if (!base && !URL.canParse(link)) throw new Error(`Use an absolute URL in ${name}: ${link}`)
    const target = new URL(link, base)
    if (target.origin !== new URL(site).origin) continue
    const file = decodeURIComponent(target.pathname.slice(sitePath.length)) || 'index.html'
    const fragment = decodeURIComponent(target.hash.slice(1))
    if (!target.pathname.startsWith(sitePath) || !assets.has(file) ||
        (fragment && !inspected.get(file)?.ids.has(fragment))) {
      throw new Error(`Broken Pages link from ${name}: ${link}`)
    }
  }
}

for (const [name, { links }] of inspected) checkPagesLinks(name, links, site + name)

// NuGet strips relative links. The Marketplace also references images hosted on Pages.
const listings = new MarkdownIt({ html: true })
for (const name of ['docs/nuget/README.md', 'docs/nuget/Tool.md', 'docs/nuget/VsixOverview.md', 'docs/Controls.md']) {
  const listing = listings.render(readFileSync(join(source, name), 'utf8'))
  checkPagesLinks(name, inspectHtml(listing, name).links)
}

mkdirSync(dirname(output), { recursive: true })
mkdirSync(output)
// Search Console checks this file at the site root after each deployment.
const verification = 'google8f04938b5b676ab7.html'
for (const asset of [...gallery, verification]) copyFileSync(join(galleryRoot, asset), join(output, asset))
for (const [name, body] of pages) writeFileSync(join(output, name), body)

// Keep the machine-readable entry points in sync with the published guides.
const urls = [...html.keys()].map(file => site + (file === 'index.html' ? '' : file))
writeFileSync(join(output, 'sitemap.xml'), `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${urls.map(url => `  <url><loc>${escape(url)}</loc></url>`).join('\n')}
</urlset>
`)

writeFileSync(join(output, 'robots.txt'), `User-agent: *
Allow: /

Sitemap: ${site}sitemap.xml
`)

const raw = 'https://raw.githubusercontent.com/rosapanter98/typed-xaml-wpf/main/'
const index = readFileSync(join(source, 'docs/README.md'), 'utf8')
const absoluteIndex = index.replace(/\]\(([^)]+)\)/g, (_, link) =>
  `](${new URL(link, raw + 'docs/README.md')})`)
writeFileSync(join(output, 'llms.txt'), absoluteIndex)
console.log(`Built and checked ${html.size} pages in ${output}`)
