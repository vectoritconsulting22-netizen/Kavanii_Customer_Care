// Charts for Revenue analytics: the MRR gained/lost column chart (with its table view) and the stat-tile sparkline.
// Colours: gained = violet, lost = orange (validated pair, light and dark); position above/below the zero line is the
// second encoding, so colour is never the only signal.
import { useState, type CSSProperties } from 'react';
import { formatMoney } from '../api';
import type { MonthFigures } from './revenueApi';

export const gains = (m: MonthFigures) => m.newMrrCents + m.expansionMrrCents + m.reactivationMrrCents;
export const losses = (m: MonthFigures) => m.contractionMrrCents + m.churnedMrrCents;

/** Money shown as a loss: "-$12.00", but never "-$0.00". */
export const lossMoney = (cents: number) => formatMoney(cents === 0 ? 0 : -cents);

/** "2026-05" to "May 2026". */
const shortMonths = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

export function monthLabel(month: string): string {
  const [y, m] = month.split('-').map(Number);
  if (!y || !m || m > 12) return month;
  return `${shortMonths[m - 1]} ${y}`;
}

function niceStep(x: number): number {
  const exp = Math.pow(10, Math.floor(Math.log10(x)));
  const f = x / exp;
  return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10) * exp;
}

/** Axis money: whole dollars in full under $10,000, then "$12K". */
function axisMoney(cents: number): string {
  const dollars = Math.abs(cents) / 100;
  const sign = cents < 0 ? '-' : '';
  if (dollars >= 10000) return `${sign}$${(dollars / 1000).toLocaleString('en-AU', { maximumFractionDigits: 1 })}K`;
  return `${sign}$${dollars.toLocaleString('en-AU', { maximumFractionDigits: dollars < 10 ? 2 : 0 })}`;
}

export function MovementChart({ months, onPick }: { months: MonthFigures[]; onPick: (m: MonthFigures) => void }) {
  const [hover, setHover] = useState<number | null>(null);
  const maxG = Math.max(0, ...months.map(gains));
  const maxL = Math.max(0, ...months.map(losses));
  if (maxG === 0 && maxL === 0) {
    return <p className="rv-quiet">No MRR was gained or lost in this period.</p>;
  }
  const step = niceStep(Math.max(maxG, maxL) / 2);
  const up = Math.max(maxG > 0 ? 1 : 0, Math.ceil(maxG / step));
  const down = Math.ceil(maxL / step);
  const total = (up + down) * step;
  const zero = (up * step) / total; // share of the height above the zero line
  const ticks: number[] = [];
  for (let i = up; i >= -down; i--) ticks.push(i * step);
  const n = months.length;
  const every = Math.ceil(n / 12);
  const shown = hover === null ? null : months[hover];
  const anyProvisional = months.some((m) => m.provisional && (gains(m) > 0 || losses(m) > 0));

  const tipStyle: CSSProperties | undefined =
    hover === null
      ? undefined
      : hover < n / 2
        ? { left: `calc(${((hover + 1) / n) * 100}% + 4px)` }
        : { left: `calc(${(hover / n) * 100}% - 4px)`, transform: 'translateX(-100%)' };

  return (
    <div className="rv-chart">
      <div className="rv-plot-wrap">
        <div className="rv-yaxis" aria-hidden="true">
          {ticks.map((t) => (
            <span key={t} style={{ top: `${((up * step - t) / total) * 100}%` }}>
              {axisMoney(t)}
            </span>
          ))}
        </div>
        <div className="rv-plot" role="group" aria-label="MRR gained and lost each month. Choose a month to see its customers, or switch to Table for every number.">
          {ticks.map((t) => (
            <span
              key={t}
              className={`rv-gridline${t === 0 ? ' zero' : ''}`}
              style={{ top: `${((up * step - t) / total) * 100}%` }}
              aria-hidden="true"
            />
          ))}
          <div className="rv-cols" onMouseLeave={() => setHover(null)}>
            {months.map((m, i) => {
              const g = gains(m);
              const l = losses(m);
              return (
                <button
                  key={m.month}
                  type="button"
                  className={`rv-col${m.provisional ? ' provisional' : ''}${hover === i ? ' on' : ''}`}
                  aria-label={`${m.name}${m.provisional ? ' so far' : ''}: gained ${formatMoney(g)}, lost ${formatMoney(l)}, MRR at the end ${formatMoney(m.closingMrrCents)}. Show the customers.`}
                  onMouseEnter={() => setHover(i)}
                  onFocus={() => setHover(i)}
                  onBlur={() => setHover(null)}
                  onClick={() => onPick(m)}
                >
                  {g > 0 && (
                    <span className="rv-bar gain" style={{ bottom: `${(1 - zero) * 100}%`, height: `${(g / total) * 100}%` }} />
                  )}
                  {l > 0 && <span className="rv-bar loss" style={{ top: `${zero * 100}%`, height: `${(l / total) * 100}%` }} />}
                </button>
              );
            })}
          </div>
          {shown && (
            <div className="rv-tooltip" style={tipStyle} aria-hidden="true">
              <p className="rv-tooltip-title">
                {shown.name}
                {shown.provisional && <span className="muted"> (so far)</span>}
              </p>
              <dl>
                <div>
                  <dt>
                    <span className="rv-key gain" /> Gained
                  </dt>
                  <dd>{formatMoney(gains(shown))}</dd>
                </div>
                <div className="rv-tooltip-sub">
                  <dt>New</dt>
                  <dd>{formatMoney(shown.newMrrCents)}</dd>
                </div>
                <div className="rv-tooltip-sub">
                  <dt>Expansion</dt>
                  <dd>{formatMoney(shown.expansionMrrCents)}</dd>
                </div>
                <div className="rv-tooltip-sub">
                  <dt>Reactivation</dt>
                  <dd>{formatMoney(shown.reactivationMrrCents)}</dd>
                </div>
                <div>
                  <dt>
                    <span className="rv-key loss" /> Lost
                  </dt>
                  <dd>{lossMoney(losses(shown))}</dd>
                </div>
                <div className="rv-tooltip-sub">
                  <dt>Contraction</dt>
                  <dd>{lossMoney(shown.contractionMrrCents)}</dd>
                </div>
                <div className="rv-tooltip-sub">
                  <dt>Churned</dt>
                  <dd>{lossMoney(shown.churnedMrrCents)}</dd>
                </div>
                <div className="rv-tooltip-total">
                  <dt>MRR at the end</dt>
                  <dd>{formatMoney(shown.closingMrrCents)}</dd>
                </div>
                <div className="rv-tooltip-sub">
                  <dt>Paying customers</dt>
                  <dd>{shown.customersEnd}</dd>
                </div>
              </dl>
              <p className="rv-tooltip-hint">Click to see the customers</p>
            </div>
          )}
        </div>
      </div>
      <div className="rv-xaxis" aria-hidden="true">
        {months.map((m, i) => {
          const [mon, year] = m.name.split(' ');
          const show = i % every === 0;
          return (
            <span key={m.month}>
              {show && (
                <>
                  {mon}
                  {(i === 0 || m.month.endsWith('-01')) && <small>{year}</small>}
                </>
              )}
            </span>
          );
        })}
      </div>
      {(maxL === 0 || anyProvisional) && (
        <p className="rv-chart-foot">
          {maxL === 0 && 'No MRR was lost in this period. '}
          {anyProvisional && 'The faded month is still running, so its numbers can change.'}
        </p>
      )}
    </div>
  );
}

/** A 2px trend line for a stat tile, last point marked. Decorative: the month table holds the numbers. */
export function Sparkline({ values, label }: { values: number[]; label: string }) {
  if (values.length < 2 || values.every((v) => v === values[0])) return null;
  const min = Math.min(...values);
  const max = Math.max(...values);
  const span = max - min || 1;
  const y = (v: number) => 2 + (1 - (v - min) / span) * 24;
  const x = (i: number) => (i / (values.length - 1)) * 100;
  const points = values.map((v, i) => `${x(i).toFixed(2)},${y(v).toFixed(2)}`).join(' ');
  const last = values[values.length - 1];
  return (
    <span className="rv-spark" title={label}>
      <svg viewBox="0 0 100 28" preserveAspectRatio="none" aria-hidden="true" focusable="false">
        <polyline points={points} vectorEffect="non-scaling-stroke" />
      </svg>
      <span className="rv-spark-dot" style={{ top: `${(y(last) / 28) * 100}%` }} aria-hidden="true" />
    </span>
  );
}
