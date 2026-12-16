// RetailPOS - Visual Analytics & Interactive Charting Engine
// Full Blazor Enhanced Navigation, StreamRendering, and Static SSR support

const defaultPalette = [
    '#4f46e5', // Electric Indigo
    '#3b82f6', // Bright Blue
    '#10b981', // Emerald Growth
    '#f59e0b', // Amber
    '#8b5cf6', // Violet
    '#ec4899', // Pink
    '#06b6d4', // Cyan
    '#14b8a6', // Teal
    '#f97316', // Orange
    '#6366f1'  // Indigo Accent
];

function formatNumber(num) {
    return Number(num || 0).toLocaleString('en-US', {
        minimumFractionDigits: 0,
        maximumFractionDigits: 2
    });
}

function resolveColors(count, customColors) {
    const base = customColors && customColors.length > 0 ? customColors : defaultPalette;
    const result = [];
    for (let i = 0; i < count; i++) {
        result.push(base[i % base.length]);
    }
    return result;
}

const instances = {};
let chartJsLoadPromise = null;

function ensureChartJs() {
    if (typeof Chart !== 'undefined') {
        return Promise.resolve(Chart);
    }
    if (chartJsLoadPromise) {
        return chartJsLoadPromise;
    }

    const meta = document.querySelector('meta[name="chartjs-src"]');
    const src = meta?.getAttribute('content') || '/lib/chart.umd.min.js';
    chartJsLoadPromise = new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = src;
        script.async = true;
        script.onload = () => resolve(window.Chart);
        script.onerror = (err) => {
            chartJsLoadPromise = null;
            reject(err);
        };
        document.head.appendChild(script);
    });
    return chartJsLoadPromise;
}

export const engine = {
    instances: instances,

    destroy: function (canvasId) {
        if (instances[canvasId]) {
            try {
                instances[canvasId].destroy();
            } catch (e) {
                console.warn('Error destroying chart instance', canvasId, e);
            }
            delete instances[canvasId];
        }

        if (typeof Chart !== 'undefined') {
            const existing = Chart.getChart(canvasId);
            if (existing) {
                try {
                    existing.destroy();
                } catch (e) {
                    console.warn('Error destroying existing Chart.js instance', canvasId, e);
                }
            }
        }
    },

    renderDonut: function (canvasId, labels, data, currency, customColors) {
        const canvas = typeof canvasId === 'string' ? document.getElementById(canvasId) : canvasId;
        if (!canvas || typeof Chart === 'undefined') return;
        const id = canvas.id || canvasId;

        this.destroy(id);

        const colors = resolveColors(data.length, customColors);
        const ctx = canvas.getContext('2d');

        instances[id] = new Chart(ctx, {
            type: 'doughnut',
            data: {
                labels: labels,
                datasets: [{
                    data: data,
                    backgroundColor: colors,
                    borderWidth: 2,
                    borderColor: '#ffffff',
                    hoverOffset: 6
                }]
            },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                cutout: '72%',
                plugins: {
                    legend: {
                        position: 'bottom',
                        labels: {
                            boxWidth: 12,
                            boxHeight: 12,
                            padding: 14,
                            font: { size: 11, weight: '500' },
                            color: '#475569'
                        }
                    },
                    tooltip: {
                        backgroundColor: '#0f172a',
                        titleColor: '#f8fafc',
                        bodyColor: '#e2e8f0',
                        padding: 10,
                        boxPadding: 4,
                        cornerRadius: 8,
                        callbacks: {
                            label: function (context) {
                                const val = Number(context.raw) || 0;
                                const total = context.dataset.data.reduce((a, b) => a + (Number(b) || 0), 0);
                                const pct = total > 0 ? ((val / total) * 100).toFixed(1) : 0;
                                const suffix = currency ? ` ${currency}` : '';
                                return ` ${context.label}: ${formatNumber(val)}${suffix} (${pct}%)`;
                            }
                        }
                    }
                },
                animation: {
                    duration: 650,
                    easing: 'easeOutQuart'
                }
            }
        });
    },

    renderBar: function (canvasId, labels, datasets, currency, isHorizontal) {
        const canvas = typeof canvasId === 'string' ? document.getElementById(canvasId) : canvasId;
        if (!canvas || typeof Chart === 'undefined') return;
        const id = canvas.id || canvasId;

        this.destroy(id);

        const ctx = canvas.getContext('2d');
        const processedDatasets = datasets.map((ds, index) => ({
            label: ds.label || 'Value',
            data: ds.data || [],
            backgroundColor: ds.color || defaultPalette[index % defaultPalette.length],
            borderRadius: 6,
            borderSkipped: false,
            maxBarThickness: 36
        }));

        instances[id] = new Chart(ctx, {
            type: 'bar',
            data: {
                labels: labels,
                datasets: processedDatasets
            },
            options: {
                indexAxis: isHorizontal ? 'y' : 'x',
                responsive: true,
                maintainAspectRatio: false,
                plugins: {
                    legend: {
                        display: processedDatasets.length > 1,
                        position: 'top',
                        labels: {
                            boxWidth: 12,
                            boxHeight: 12,
                            padding: 12,
                            font: { size: 11, weight: '500' },
                            color: '#475569'
                        }
                    },
                    tooltip: {
                        backgroundColor: '#0f172a',
                        titleColor: '#f8fafc',
                        bodyColor: '#e2e8f0',
                        padding: 10,
                        boxPadding: 4,
                        cornerRadius: 8,
                        callbacks: {
                            label: function (context) {
                                const val = Number(context.raw) || 0;
                                const suffix = currency === '%' ? '%' : (currency ? ` ${currency}` : '');
                                return ` ${context.dataset.label}: ${formatNumber(val)}${suffix}`;
                            }
                        }
                    }
                },
                scales: {
                    x: {
                        grid: {
                            display: isHorizontal,
                            color: 'rgba(226, 232, 240, 0.7)'
                        },
                        ticks: {
                            font: { size: 10 },
                            color: '#64748b',
                            callback: function (val) {
                                return isHorizontal ? (formatNumber(val) + (currency === '%' ? '%' : '')) : this.getLabelForValue(val);
                            }
                        }
                    },
                    y: {
                        grid: {
                            display: !isHorizontal,
                            color: 'rgba(226, 232, 240, 0.7)'
                        },
                        ticks: {
                            font: { size: 10 },
                            color: '#64748b',
                            callback: function (val) {
                                return !isHorizontal ? (formatNumber(val) + (currency === '%' ? '%' : '')) : this.getLabelForValue(val);
                            }
                        }
                    }
                },
                animation: {
                    duration: 650,
                    easing: 'easeOutQuart'
                }
            }
        });
    },

    renderLine: function (canvasId, labels, datasets, currency) {
        const canvas = typeof canvasId === 'string' ? document.getElementById(canvasId) : canvasId;
        if (!canvas || typeof Chart === 'undefined') return;
        const id = canvas.id || canvasId;

        this.destroy(id);

        const ctx = canvas.getContext('2d');
        const processedDatasets = datasets.map((ds, index) => {
            const color = ds.color || defaultPalette[index % defaultPalette.length];
            const isDashed = Boolean(ds.dashed);
            const shouldFill = ds.fill !== undefined ? Boolean(ds.fill) : !isDashed;
            return {
                label: ds.label || 'Value',
                data: ds.data || [],
                borderColor: color,
                backgroundColor: color + '1a', // 10% opacity area fill
                fill: shouldFill,
                borderDash: isDashed ? [6, 4] : undefined,
                tension: 0.35,
                borderWidth: ds.borderWidth || (isDashed ? 2 : 2.5),
                pointRadius: ds.pointRadius !== undefined ? ds.pointRadius : (isDashed ? 0 : 2.5),
                pointHoverRadius: 6,
                pointBackgroundColor: '#ffffff',
                pointBorderColor: color,
                pointBorderWidth: 2,
                spanGaps: ds.spanGaps !== undefined ? Boolean(ds.spanGaps) : false
            };
        });

        instances[id] = new Chart(ctx, {
            type: 'line',
            data: {
                labels: labels,
                datasets: processedDatasets
            },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                interaction: {
                    mode: 'index',
                    intersect: false
                },
                plugins: {
                    legend: {
                        display: processedDatasets.length > 1,
                        position: 'top',
                        labels: {
                            boxWidth: 12,
                            boxHeight: 12,
                            padding: 12,
                            font: { size: 11, weight: '500' },
                            color: '#475569'
                        }
                    },
                    tooltip: {
                        backgroundColor: '#0f172a',
                        titleColor: '#f8fafc',
                        bodyColor: '#e2e8f0',
                        padding: 10,
                        boxPadding: 4,
                        cornerRadius: 8,
                        callbacks: {
                            label: function (context) {
                                const val = Number(context.raw) || 0;
                                const suffix = currency === '%' ? '%' : (currency ? ` ${currency}` : '');
                                return ` ${context.dataset.label}: ${formatNumber(val)}${suffix}`;
                            }
                        }
                    }
                },
                scales: {
                    x: {
                        grid: { color: 'transparent' },
                        ticks: { font: { size: 10 }, color: '#64748b' }
                    },
                    y: {
                        grid: { color: 'rgba(226, 232, 240, 0.7)' },
                        ticks: {
                            font: { size: 10 },
                            color: '#64748b',
                            callback: function (val) {
                                return formatNumber(val) + (currency === '%' ? '%' : '');
                            }
                        }
                    }
                },
                animation: {
                    duration: 650,
                    easing: 'easeOutQuart'
                }
            }
        });
    },

    initDeclarativeCharts: function () {
        const chartElements = document.querySelectorAll('canvas[data-chart]');
        if (chartElements.length === 0) {
            return;
        }

        if (typeof Chart === 'undefined') {
            ensureChartJs()
                .then(() => engine.initDeclarativeCharts())
                .catch(e => console.error('Failed to lazy-load Chart.js', e));
            return;
        }

        chartElements.forEach(canvas => {
            const type = canvas.dataset.chart;
            const canvasId = canvas.id;
            if (!canvasId) return;

            const chartOnElement = Chart.getChart(canvas);
            const payloadKey = `${type}|${canvas.dataset.labels || ''}|${canvas.dataset.values || ''}|${canvas.dataset.datasets || ''}|${canvas.dataset.colors || ''}|${canvas.dataset.horizontal || ''}`;
            if (canvas._lastPayload === payloadKey && chartOnElement) {
                return; // Up to date and chart is actively attached to this canvas
            }

            // Cleanup any stale instance tied to this ID from an old detached element
            const staleInstance = Chart.getChart(canvasId);
            if (staleInstance && staleInstance.canvas !== canvas) {
                try { staleInstance.destroy(); } catch (_) {}
            }

            try {
                const labels = JSON.parse(canvas.dataset.labels || '[]');
                const currency = canvas.dataset.currency || '';

                if (type === 'donut') {
                    const data = JSON.parse(canvas.dataset.values || '[]');
                    const colors = canvas.dataset.colors ? JSON.parse(canvas.dataset.colors) : null;
                    engine.renderDonut(canvas, labels, data, currency, colors);
                    canvas._lastPayload = payloadKey;
                } else if (type === 'bar') {
                    const datasets = JSON.parse(canvas.dataset.datasets || '[]');
                    const isHorizontal = canvas.dataset.horizontal === 'true';
                    engine.renderBar(canvas, labels, datasets, currency, isHorizontal);
                    canvas._lastPayload = payloadKey;
                } else if (type === 'line') {
                    const datasets = JSON.parse(canvas.dataset.datasets || '[]');
                    engine.renderLine(canvas, labels, datasets, currency);
                    canvas._lastPayload = payloadKey;
                }
            } catch (e) {
                console.error('Failed to parse chart data for', canvasId, e);
            }
        });
    }
};

let scheduleTimer = null;
function scheduleInit() {
    clearTimeout(scheduleTimer);
    scheduleTimer = setTimeout(() => {
        requestAnimationFrame(() => engine.initDeclarativeCharts());
    }, 30);
}

function hookBlazorNavigation() {
    if (typeof window !== 'undefined' && window.Blazor && typeof window.Blazor.addEventListener === 'function') {
        window.Blazor.addEventListener('enhancedload', scheduleInit);
        window.Blazor.addEventListener('enhancednavigationend', scheduleInit);
        return true;
    }
    return false;
}

// Initializer function called by Blazor module lifecycle
export function initialize(blazor) {
    if (blazor && typeof blazor.addEventListener === 'function') {
        blazor.addEventListener('enhancedload', scheduleInit);
        blazor.addEventListener('enhancednavigationend', scheduleInit);
    }
    scheduleInit();
}

// Attach globally for inline/razor/JS interop backward compatibility
if (typeof window !== 'undefined') {
    window.PosCharts = engine;
    window.JASCharts = engine;

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', scheduleInit);
    } else {
        scheduleInit();
    }

    // Try hooking Blazor enhanced navigation immediately and poll if needed
    if (!hookBlazorNavigation()) {
        let attempts = 0;
        const blazorPoller = setInterval(() => {
            attempts++;
            if (hookBlazorNavigation() || attempts > 50) {
                clearInterval(blazorPoller);
            }
        }, 100);
    }

    // Window / Document DOM lifecycle events
    window.addEventListener('load', scheduleInit);
    window.addEventListener('pageshow', scheduleInit);
    document.addEventListener('DOMContentLoaded', scheduleInit);

    // Dynamic StreamRendering & DOM insertion watcher
    if (typeof MutationObserver !== 'undefined' && document.body) {
        const observer = new MutationObserver((mutations) => {
            for (const m of mutations) {
                if (m.type === 'childList') {
                    for (const n of m.addedNodes) {
                        if (n.nodeType === 1 && (n.matches?.('canvas[data-chart]') || n.querySelector?.('canvas[data-chart]'))) {
                            scheduleInit();
                            return;
                        }
                    }
                } else if (m.type === 'attributes' && m.target?.matches?.('canvas[data-chart]')) {
                    scheduleInit();
                    return;
                }
            }
        });
        observer.observe(document.body, {
            childList: true,
            subtree: true,
            attributes: true,
            attributeFilter: ['data-values', 'data-labels', 'data-datasets', 'data-chart']
        });
    }
}

export const PosCharts = engine;
export const JASCharts = engine;
export default engine;
