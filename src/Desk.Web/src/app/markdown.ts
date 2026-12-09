export function renderMarkdown(source: string): string {
  const escaped = source
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;');
  const lines = escaped.split('\n');
  const html: string[] = [];
  let index = 0;
  let inCode = false;
  const code: string[] = [];
  const list: string[] = [];

  const flushList = () => {
    if (list.length === 0) {
      return;
    }
    html.push('<ul>' + list.map((item) => '<li>' + inline(item) + '</li>').join('') + '</ul>');
    list.length = 0;
  };

  while (index < lines.length) {
    const line = lines[index];
    if (line.startsWith('```')) {
      if (inCode) {
        html.push('<pre><code>' + code.join('\n') + '</code></pre>');
        code.length = 0;
        inCode = false;
      } else {
        flushList();
        inCode = true;
      }
      index++;
      continue;
    }
    if (inCode) {
      code.push(line);
      index++;
      continue;
    }
    if (line.startsWith('|')) {
      flushList();
      const rows: string[][] = [];
      while (index < lines.length && lines[index].startsWith('|')) {
        const cells = lines[index].split('|').slice(1, -1).map((cell) => cell.trim());
        if (!cells.every((cell) => /^:?-+:?$/.test(cell))) {
          rows.push(cells);
        }
        index++;
      }
      if (rows.length > 0) {
        const head = rows[0];
        const body = rows.slice(1);
        html.push(
          '<table><thead><tr>' +
            head.map((cell) => '<th>' + inline(cell) + '</th>').join('') +
            '</tr></thead><tbody>' +
            body.map((row) => '<tr>' + row.map((cell) => '<td>' + inline(cell) + '</td>').join('') + '</tr>').join('') +
            '</tbody></table>'
        );
      }
      continue;
    }
    const heading = /^(#{1,3})\s+(.*)$/.exec(line);
    if (heading) {
      flushList();
      const level = heading[1].length;
      html.push(`<h${level}>${inline(heading[2])}</h${level}>`);
      index++;
      continue;
    }
    if (line.startsWith('- ')) {
      list.push(line.slice(2));
      index++;
      continue;
    }
    if (line.trim() === '') {
      flushList();
      index++;
      continue;
    }
    flushList();
    html.push('<p>' + inline(line) + '</p>');
    index++;
  }
  flushList();
  if (code.length > 0) {
    html.push('<pre><code>' + code.join('\n') + '</code></pre>');
  }
  return html.join('');
}

function inline(text: string): string {
  return text
    .replace(/`([^`]+)`/g, '<code>$1</code>')
    .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
    .replace(/\[([^\]]+)\]\(([^)]+)\)/g, '<a href="$2">$1</a>');
}
