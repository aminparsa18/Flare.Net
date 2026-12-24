// Run with: npm run test:unit (node:test through tsx - no test framework dependency).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
	classBreaks,
	classColorVar,
	classIndex,
	classRanges,
	isRegionCode,
	parseCountryKey,
	parseLogsVisualization,
	regionName,
	summarizeCountries,
	DEFAULT_COUNTRY_KEY
} from './country-map.ts';

test('parseLogsVisualization: only countryMap is a map, anything else stays the volume chart', () => {
	assert.equal(parseLogsVisualization('countryMap'), 'countryMap');
	for (const raw of [undefined, null, 'volume', 'timeSeries', 'heatmap', 42]) assert.equal(parseLogsVisualization(raw), 'volume');
});

test('parseCountryKey: trims, and falls back to the GeoIP default', () => {
	assert.equal(parseCountryKey(' client.geo.country.iso_code '), 'client.geo.country.iso_code');
	for (const raw of [undefined, '', '   ', 7]) assert.equal(parseCountryKey(raw), DEFAULT_COUNTRY_KEY);
});

test('isRegionCode / regionName: two-letter upper-case region codes only', () => {
	assert.ok(isRegionCode('US'));
	assert.ok(isRegionCode('XK'));
	assert.ok(!isRegionCode('us'));
	assert.ok(!isRegionCode('USA'));
	assert.ok(!isRegionCode('ZZ'));
	assert.ok(!isRegionCode(''));
	assert.equal(regionName('DE', 'en'), 'Germany');
	assert.equal(regionName('DE', 'fr'), 'Allemagne');
});

test('summarizeCountries: sorts every value into mapped, unmapped, unknown and missing', () => {
	const drawn = new Set(['US', 'DE']);
	const s = summarizeCountries(
		[
			{ value: 'US', count: 50 },
			{ value: '', count: 30 },
			{ value: 'DE', count: 10 },
			{ value: 'AQ', count: 4 },
			{ value: 'us', count: 3 },
			{ value: 'NOPE', count: 2 },
			{ value: 'FR', count: 0 }
		],
		drawn
	);
	assert.equal(s.total, 99);
	assert.equal(s.missing, 30);
	assert.equal(s.unmapped, 4);
	assert.equal(s.unknown, 5);
	assert.equal(s.peak, 50);
	assert.deepEqual([...s.byCode], [['US', 50], ['DE', 10]]);
	assert.deepEqual(
		s.rows.map((r) => [r.value, r.kind]),
		[['US', 'mapped'], ['', 'missing'], ['DE', 'mapped'], ['AQ', 'unmapped'], ['us', 'unknown'], ['NOPE', 'unknown']]
	);
	assert.equal(s.truncated, false);
});

test('summarizeCountries: reports a result that hit the limit', () => {
	const values = Array.from({ length: 3 }, (_, i) => ({ value: `X${i}`, count: 1 }));
	assert.equal(summarizeCountries(values, new Set(), 3).truncated, true);
});

test('classBreaks: one class per value for small peaks', () => {
	assert.deepEqual(classBreaks(0), []);
	assert.deepEqual(classBreaks(1), [1]);
	assert.deepEqual(classBreaks(3), [1, 2, 3]);
});

test('classBreaks: log-spaced, strictly increasing, ending at the peak', () => {
	for (const peak of [6, 10, 99, 1000, 123_456, 9_999_999]) {
		const breaks = classBreaks(peak);
		assert.ok(breaks.length >= 2 && breaks.length <= 5, `peak ${peak}: ${breaks}`);
		assert.equal(breaks.at(-1), peak);
		for (let i = 1; i < breaks.length; i++) assert.ok(breaks[i] > breaks[i - 1], `peak ${peak}: ${breaks}`);
	}
	// Log spacing: the first class covers far less than a fifth of the range.
	assert.ok(classBreaks(100_000)[0] < 100);
});

test('classIndex / classRanges: every count from 1 to the peak lands in exactly one class', () => {
	const breaks = classBreaks(5000);
	const ranges = classRanges(breaks);
	assert.equal(ranges[0].from, 1);
	for (let i = 1; i < ranges.length; i++) assert.equal(ranges[i].from, ranges[i - 1].to + 1);
	for (const count of [1, 2, 17, 499, 5000]) {
		const i = classIndex(count, breaks);
		assert.ok(i >= 0 && count >= ranges[i].from && count <= ranges[i].to);
	}
	assert.equal(classIndex(0, breaks), -1);
	assert.equal(classIndex(5001, breaks), -1);
});

test('classColorVar: fewer classes use the darkest tokens', () => {
	assert.equal(classColorVar(0, 5), '--map-1');
	assert.equal(classColorVar(4, 5), '--map-5');
	assert.equal(classColorVar(0, 1), '--map-5');
	assert.equal(classColorVar(0, 2), '--map-4');
});
