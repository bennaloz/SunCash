import type { EChartsCoreOption } from 'echarts/core';
import { token } from './format';

/**
 * Pezzi comuni dei grafici: assi e griglia recessivi, tooltip con le unità e i numeri in italiano,
 * segni sottili. Colori solo dai token di styles.css. Un grafico ha un solo asse y: misure diverse
 * vanno in grafici diversi, allineati sullo stesso asse x.
 */

/** Formatta un valore per il tooltip; <code>null</code> → «—». */
export type Fmt = (v: number | null | undefined) => string;

/** Una serie: nome, token del colore, formato nel tooltip. */
export interface SeriesSpec {
  name: string;
  color: string;
  fmt: Fmt;
}

/** Asse x a categorie, etichette in grigio. */
export function categoryAxis(labels: string[]) {
  const muted = token('--text-muted');
  return {
    type: 'category',
    data: labels,
    axisLabel: { color: muted, hideOverlap: true },
    axisLine: { lineStyle: { color: token('--border') } },
    axisTick: { show: false },
  };
}

/** Asse y unico, con l'unità come nome e le etichette già formattate. */
export function valueAxis(unit: string, label?: (v: number) => string) {
  const muted = token('--text-muted');
  return {
    type: 'value',
    name: unit,
    nameTextStyle: { color: muted, align: 'left' },
    axisLabel: { color: muted, formatter: label },
    splitLine: { lineStyle: { color: token('--border'), width: 1 } },
  };
}

/**
 * Tooltip sull'asse: titolo (es. l'ora e la fascia) e una riga per serie con il suo formato.
 * Le serie senza dato mostrano «—», così si vede che manca invece di sparire.
 */
export function axisTooltip(specs: SeriesSpec[], title: (index: number) => string, footer?: (index: number) => string) {
  const byName = new Map(specs.map(s => [s.name, s]));
  return {
    trigger: 'axis',
    axisPointer: { type: 'line', lineStyle: { color: token('--text-muted'), width: 1 } },
    backgroundColor: token('--surface'),
    borderColor: token('--border'),
    textStyle: { color: token('--text') },
    confine: true,
    formatter: (params: { dataIndex: number; seriesName: string; marker: string; value: number | null }[]) => {
      if (!params.length) return '';
      const i = params[0].dataIndex;
      const lines = params.map(p => `${p.marker}${p.seriesName}: <b>${(byName.get(p.seriesName)?.fmt ?? String)(p.value)}</b>`);
      const extra = footer?.(i);
      return [`<b>${title(i)}</b>`, ...lines, ...(extra ? [`<span style="color:${token('--text-muted')}">${extra}</span>`] : [])].join('<br>');
    },
  };
}

/** Legenda in alto: c'è sempre con due o più serie, i colori da soli non bastano. */
export function legend() {
  return { top: 0, left: 0, icon: 'roundRect', itemWidth: 12, itemHeight: 12, textStyle: { color: token('--text-muted') } };
}

/**
 * Barre sottili con l'estremo arrotondato e la base squadrata. In una pila si arrotonda solo il
 * segmento in cima: <code>top</code> dice, barra per barra, se questa serie lo è (vero quando la
 * serie sopra è vuota in quell'intervallo).
 */
export function bar(spec: SeriesSpec, data: (number | null)[], stack?: string, top: boolean | boolean[] = true) {
  const color = token(spec.color);
  const rounded = (i: number) => (Array.isArray(top) ? top[i] : top);
  return {
    name: spec.name,
    type: 'bar',
    stack,
    data: data.map((value, i) => ({ value, itemStyle: { borderRadius: rounded(i) ? [4, 4, 0, 0] : 0 } })),
    barMaxWidth: 24,
    itemStyle: { color, borderColor: token('--surface'), borderWidth: stack ? 1 : 0 },
    emphasis: { focus: 'series' },
  };
}

/** Linea da 2px, a gradini per le grandezze per intervallo. */
export function line(spec: SeriesSpec, data: (number | null)[], opts: { step?: boolean; symbols?: boolean } = {}) {
  const color = token(spec.color);
  return {
    name: spec.name,
    type: 'line',
    data,
    step: opts.step ? 'end' : undefined,
    showSymbol: opts.symbols ?? false,
    symbolSize: 8,
    connectNulls: false,
    lineStyle: { color, width: 2, cap: 'round', join: 'round' },
    itemStyle: { color, borderColor: token('--surface'), borderWidth: 2 },
    emphasis: { focus: 'series' },
  };
}

/** Telefono: la legenda va su più righe e serve più spazio sopra il grafico (stessa soglia di styles.css). */
const narrow = () => window.matchMedia('(max-width: 860px)').matches;

/** Griglia con spazio per la legenda in alto, l'unità dell'asse e le etichette degli assi. */
export function grid(): EChartsCoreOption {
  return { left: 8, right: 16, top: narrow() ? 80 : 56, bottom: 8, containLabel: true };
}
