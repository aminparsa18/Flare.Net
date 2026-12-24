// Run with: npm run test:unit. A country map Logs panel (ADR-0294) through the Grafana
// export and back through the Grafana import.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { buildGrafanaDashboard } from './grafana-export.ts';
import { parseGrafanaDashboard } from './grafana-import.ts';
import type { DashboardPanel } from '#lib/dashboards-api.ts';

function logsPanel(extra: Partial<DashboardPanel>): DashboardPanel {
	return {
		id: 'p1',
		panelType: 'Logs',
		title: 'Visitors',
		layout: { x: 0, y: 0, w: 6, h: 4 },
		query: { timeRangePreset: '1h', customRange: null, services: ['shop'], severityNumbers: [], search: '', attributeFilters: [], bodyJsonFilters: [], postProcessFunctions: [], timeShiftSeconds: null },
		...extra
	} as DashboardPanel;
}

function exportOne(panel: DashboardPanel): Record<string, unknown> {
	const result = buildGrafanaDashboard({ name: 'd', layout: { panels: [panel] } as never }, []);
	return (result.dashboard as { panels: Record<string, unknown>[] }).panels[0];
}

test('a country map exports as a Geomap with an instant per-country count', () => {
	const json = exportOne(logsPanel({ visualization: 'countryMap', countryKey: 'client.geo.country.iso_code' }));
	assert.equal(json.type, 'geomap');
	const target = (json.targets as { expr: string; queryType: string }[])[0];
	assert.equal(target.queryType, 'instant');
	assert.equal(target.expr, 'sum by (client_geo_country_iso_code) (count_over_time({service_name="shop"} [$__range]))');
	const layer = (json.options as { layers: { location: { mode: string; lookup: string } }[] }).layers[0];
	assert.deepEqual(layer.location, { mode: 'lookup', lookup: 'client_geo_country_iso_code', gazetteer: 'public/gazetteer/countries.json' });
	assert.match(String(json.description), /sized markers/);
});

test('the default key is geo.country.iso_code', () => {
	const json = exportOne(logsPanel({ visualization: 'countryMap' }));
	assert.match((json.targets as { expr: string }[])[0].expr, /^sum by \(geo_country_iso_code\)/);
});

test('a Logs panel without the map still exports as the volume chart', () => {
	assert.equal(exportOne(logsPanel({})).type, 'timeseries');
});

test('a Grafana Geomap imports as a country map Logs panel', () => {
	const exported = buildGrafanaDashboard({ name: 'd', layout: { panels: [logsPanel({ visualization: 'countryMap' })] } as never }, []);
	const imported = parseGrafanaDashboard(exported.dashboard);
	assert.ok(imported);
	assert.equal(imported.layout.panels[0].panelType, 'Logs');
	assert.equal(imported.layout.panels[0].visualization, 'countryMap');
});
