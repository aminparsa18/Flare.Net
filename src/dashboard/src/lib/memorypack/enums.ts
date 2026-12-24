// Hand-written adapters between MemoryPack's generated numeric `const enum`s and the
// string-literal union types this dashboard's components already compare against (e.g.
// `auth.currentUser.role === 'Admin'` in `+layout.svelte`/`nav-links.ts`).
//
// MemoryPack's TypeScript generator encodes a C# enum as its raw numeric ordinal (`const
// enum UserRole { Admin = 0, Member = 1, Viewer = 2 }` - see
// `#lib/generated/memorypack/UserRole.ts`), never its member name - unlike the JSON path,
// which used `UseStringEnumConverter` to put the name itself on the wire. Every one of
// this dashboard's ~20 components that reads a role/status/kind field does so as a string
// literal, not a number, and none of those components are in this migration's scope (only
// the 16 `lib/*-api.ts` + `api.ts` client files are - see
// docs-internal/investigations/memorypack-serialization-migration-scope.md's Phase 2
// section). Rather than widen the diff to every consumer, every hand-written `-api.ts`
// function that touches an enum-bearing field converts at the boundary: decode the
// generated class, map its numeric field through this file back to the exact same string
// literal the JSON path always produced, and return the same public interface shape this
// module already exported - zero change needed outside `lib/`.

import { UserRole } from '#lib/generated/memorypack/UserRole.ts';
import { IngestionSignal } from '#lib/generated/memorypack/IngestionSignal.ts';
import { ThresholdComparator } from '#lib/generated/memorypack/ThresholdComparator.ts';
import { MetricPointType } from '#lib/generated/memorypack/MetricPointType.ts';
import { MetricPostProcessFunctionType } from '#lib/generated/memorypack/MetricPostProcessFunctionType.ts';
import { LogPostProcessFunctionType } from '#lib/generated/memorypack/LogPostProcessFunctionType.ts';

/** Matches `AuthModels.cs`'s `Flare.Identity.Users.UserRole` member order exactly - see that file's remarks on why renaming a member is a schema/claims-breaking change, not just a rename (so this order is exactly as stable as the enum itself). */
const USER_ROLE_NAMES = ['Admin', 'Member', 'Viewer'] as const;

export type UserRoleName = (typeof USER_ROLE_NAMES)[number];

export function userRoleToString(value: UserRole): UserRoleName {
	return USER_ROLE_NAMES[value];
}

export function userRoleFromString(value: UserRoleName): UserRole {
	return USER_ROLE_NAMES.indexOf(value) as UserRole;
}

/** Matches `IngestionModels.cs`'s `IngestionSignal` member order. */
const INGESTION_SIGNAL_NAMES = ['Logs', 'Traces', 'Metrics', 'Profiles'] as const;

export type IngestionSignalName = (typeof INGESTION_SIGNAL_NAMES)[number];

export function ingestionSignalToString(value: IngestionSignal): IngestionSignalName {
	return INGESTION_SIGNAL_NAMES[value];
}

export function ingestionSignalFromString(value: IngestionSignalName): IngestionSignal {
	return INGESTION_SIGNAL_NAMES.indexOf(value) as IngestionSignal;
}

/** Matches `IngestionModels.cs`'s `IngestionProtocol` member order. Not itself MemoryPack-TS-generated (no generated type references it - `IngestionBucketPoint`, its only consumer, is hand-written), so this is a plain hand-coded ordinal mapping, not paired with a `#lib/generated/memorypack/IngestionProtocol.js` import the way `IngestionSignal` above is. */
const INGESTION_PROTOCOL_NAMES = ['Grpc', 'Http', 'Scrape'] as const;

export type IngestionProtocolName = (typeof INGESTION_PROTOCOL_NAMES)[number];

export function ingestionProtocolToString(value: number): IngestionProtocolName {
	return INGESTION_PROTOCOL_NAMES[value];
}

export function ingestionProtocolFromString(value: IngestionProtocolName): number {
	return INGESTION_PROTOCOL_NAMES.indexOf(value);
}

/** Matches `SavedViewModels.cs`'s `SavedViewPageType` member order. Not itself MemoryPack-TS-generated (no generated type references it - every consumer, `SavedView`/`SavedViewRequest`, is hand-written because of `State`'s `JsonElement` member - see `SavedView.ts`'s header comment), so this is a plain hand-coded ordinal mapping. */
const SAVED_VIEW_PAGE_TYPE_NAMES = ['Logs', 'Traces', 'Metrics', 'Funnels'] as const;

export type SavedViewPageTypeName = (typeof SAVED_VIEW_PAGE_TYPE_NAMES)[number];

export function savedViewPageTypeToString(value: number): SavedViewPageTypeName {
	return SAVED_VIEW_PAGE_TYPE_NAMES[value];
}

export function savedViewPageTypeFromString(value: SavedViewPageTypeName): number {
	return SAVED_VIEW_PAGE_TYPE_NAMES.indexOf(value);
}

/** Matches `LogFilter.cs`'s `AttributeBag` member order. Not itself MemoryPack-TS-generated - see `SavedViewPageTypeName`'s comment above for why (`AttributeFilter`, its only consumer, is hand-written). */
const ATTRIBUTE_BAG_NAMES = ['Log', 'Resource', 'Scope'] as const;

export type AttributeBagName = (typeof ATTRIBUTE_BAG_NAMES)[number];

export function attributeBagToString(value: number): AttributeBagName {
	return ATTRIBUTE_BAG_NAMES[value];
}

export function attributeBagFromString(value: AttributeBagName): number {
	return ATTRIBUTE_BAG_NAMES.indexOf(value);
}

/** Matches `LogFilter.cs`'s `AttributeFilterOperator` member order. Not itself MemoryPack-TS-generated - same reasoning `AttributeBagName` gives (`AttributeFilter`, its only consumer, is hand-written). `Regex`/`NotRegex`/`In`/`NotIn`/`GreaterThan`/`GreaterThanOrEqual`/`LessThan`/`LessThanOrEqual` are appended, matching the C# enum's own append-only ordinal-stability requirement. */
const ATTRIBUTE_FILTER_OPERATOR_NAMES = ['Equals', 'NotEquals', 'Exists', 'Absent', 'Regex', 'NotRegex', 'In', 'NotIn', 'GreaterThan', 'GreaterThanOrEqual', 'LessThan', 'LessThanOrEqual'] as const;

export type AttributeFilterOperatorName = (typeof ATTRIBUTE_FILTER_OPERATOR_NAMES)[number];

export function attributeFilterOperatorToString(value: number): AttributeFilterOperatorName {
	return ATTRIBUTE_FILTER_OPERATOR_NAMES[value];
}

export function attributeFilterOperatorFromString(value: AttributeFilterOperatorName): number {
	return ATTRIBUTE_FILTER_OPERATOR_NAMES.indexOf(value);
}

/** Matches `LogFilter.cs`'s `BodyJsonFilterOperator` member order. Not itself MemoryPack-TS-generated - same reasoning `AttributeFilterOperatorName` gives (`BodyJsonFilter`, its only consumer, is hand-written). Same first eight members/order as `AttributeFilterOperatorName`, plus the array-only `Has`/`NotHas` (kept as its own const anyway, mirroring the backend's own separate-enum choice). */
const BODY_JSON_FILTER_OPERATOR_NAMES = ['Equals', 'NotEquals', 'Exists', 'Absent', 'Regex', 'NotRegex', 'In', 'NotIn', 'Has', 'NotHas'] as const;

export type BodyJsonFilterOperatorName = (typeof BODY_JSON_FILTER_OPERATOR_NAMES)[number];

export function bodyJsonFilterOperatorToString(value: number): BodyJsonFilterOperatorName {
	return BODY_JSON_FILTER_OPERATOR_NAMES[value];
}

export function bodyJsonFilterOperatorFromString(value: BodyJsonFilterOperatorName): number {
	return BODY_JSON_FILTER_OPERATOR_NAMES.indexOf(value);
}

/** Matches `AlertModels.cs`'s `ThresholdComparator` member order. */
const THRESHOLD_COMPARATOR_NAMES = ['GreaterThanOrEqual', 'LessThan'] as const;

export type ThresholdComparatorName = (typeof THRESHOLD_COMPARATOR_NAMES)[number];

export function thresholdComparatorToString(value: ThresholdComparator): ThresholdComparatorName {
	return THRESHOLD_COMPARATOR_NAMES[value];
}

export function thresholdComparatorFromString(value: ThresholdComparatorName): ThresholdComparator {
	return THRESHOLD_COMPARATOR_NAMES.indexOf(value) as ThresholdComparator;
}

/** Matches `MetricModels.cs`'s `MetricPointType` member order. */
const METRIC_POINT_TYPE_NAMES = ['Gauge', 'Sum', 'Histogram', 'ExponentialHistogram'] as const;

export type MetricPointTypeName = (typeof METRIC_POINT_TYPE_NAMES)[number];

export function metricPointTypeToString(value: MetricPointType): MetricPointTypeName {
	return METRIC_POINT_TYPE_NAMES[value];
}

export function metricPointTypeFromString(value: MetricPointTypeName): MetricPointType {
	return METRIC_POINT_TYPE_NAMES.indexOf(value) as MetricPointType;
}

/** Matches `MetricModels.cs`'s `MetricPostProcessFunctionType` member order. */
const METRIC_POST_PROCESS_FUNCTION_TYPE_NAMES = [
	'ClampMin',
	'ClampMax',
	'Absolute',
	'Log2',
	'Log10',
	'CumulativeSum',
	'EwmaSmoothing',
	'MedianSmoothing'
] as const;

export type MetricPostProcessFunctionTypeName = (typeof METRIC_POST_PROCESS_FUNCTION_TYPE_NAMES)[number];

export function metricPostProcessFunctionTypeToString(value: MetricPostProcessFunctionType): MetricPostProcessFunctionTypeName {
	return METRIC_POST_PROCESS_FUNCTION_TYPE_NAMES[value];
}

export function metricPostProcessFunctionTypeFromString(value: MetricPostProcessFunctionTypeName): MetricPostProcessFunctionType {
	return METRIC_POST_PROCESS_FUNCTION_TYPE_NAMES.indexOf(value) as MetricPostProcessFunctionType;
}

/** Matches `LogAggregateRequest.cs`'s `LogPostProcessFunctionType` member order - the Logs-explorer counterpart to `MetricPostProcessFunctionType` above (ADR-0041). */
const LOG_POST_PROCESS_FUNCTION_TYPE_NAMES = [
	'ClampMin',
	'ClampMax',
	'Absolute',
	'Log2',
	'Log10',
	'CumulativeSum',
	'EwmaSmoothing',
	'MedianSmoothing'
] as const;

export type LogPostProcessFunctionTypeName = (typeof LOG_POST_PROCESS_FUNCTION_TYPE_NAMES)[number];

export function logPostProcessFunctionTypeToString(value: LogPostProcessFunctionType): LogPostProcessFunctionTypeName {
	return LOG_POST_PROCESS_FUNCTION_TYPE_NAMES[value];
}

export function logPostProcessFunctionTypeFromString(value: LogPostProcessFunctionTypeName): LogPostProcessFunctionType {
	return LOG_POST_PROCESS_FUNCTION_TYPE_NAMES.indexOf(value) as LogPostProcessFunctionType;
}

/** Matches `AlertModels.cs`'s `AlertConditionKind` member order. Not itself MemoryPack-TS-generated - `AlertRule`/`AlertRuleRequest`, its only consumers, are hand-written (nest `LogFilter`). */
const ALERT_CONDITION_KIND_NAMES = ['LogCount', 'MetricThreshold', 'ExceptionCount', 'Anomaly', 'SloBurnRate', 'ReleaseErrors', 'CrashFreeRate'] as const;

export type AlertConditionKindName = (typeof ALERT_CONDITION_KIND_NAMES)[number];

export function alertConditionKindToString(value: number): AlertConditionKindName {
	return ALERT_CONDITION_KIND_NAMES[value];
}

export function alertConditionKindFromString(value: AlertConditionKindName): number {
	return ALERT_CONDITION_KIND_NAMES.indexOf(value);
}

/** Matches `AlertModels.cs`'s `AlertSeverity` member order (`Critical` first - it's the intended default). Not itself MemoryPack-TS-generated, same reason as `AlertConditionKindName` above. */
const ALERT_SEVERITY_NAMES = ['Critical', 'Error', 'Warning', 'Info'] as const;

export type AlertSeverityName = (typeof ALERT_SEVERITY_NAMES)[number];

export const ALERT_SEVERITIES: readonly AlertSeverityName[] = ALERT_SEVERITY_NAMES;

export function alertSeverityToString(value: number): AlertSeverityName {
	return ALERT_SEVERITY_NAMES[value] ?? 'Critical';
}

export function alertSeverityFromString(value: AlertSeverityName): number {
	return ALERT_SEVERITY_NAMES.indexOf(value);
}

/** Matches `AlertModels.cs`'s `AnomalySeasonality` member order. Not itself MemoryPack-TS-generated - `AnomalyCondition.ts` is hand-written, same as `AlertConditionKindName` above. */
const ANOMALY_SEASONALITY_NAMES = ['Daily', 'Weekly'] as const;

export type AnomalySeasonalityName = (typeof ANOMALY_SEASONALITY_NAMES)[number];

export function anomalySeasonalityToString(value: number): AnomalySeasonalityName {
	return ANOMALY_SEASONALITY_NAMES[value];
}

export function anomalySeasonalityFromString(value: AnomalySeasonalityName): number {
	return ANOMALY_SEASONALITY_NAMES.indexOf(value);
}

/** Matches `AlertModels.cs`'s `AnomalyDirection` member order (`Both` first - it's the intended default). */
const ANOMALY_DIRECTION_NAMES = ['Both', 'Above', 'Below'] as const;

export type AnomalyDirectionName = (typeof ANOMALY_DIRECTION_NAMES)[number];

export function anomalyDirectionToString(value: number): AnomalyDirectionName {
	return ANOMALY_DIRECTION_NAMES[value];
}

export function anomalyDirectionFromString(value: AnomalyDirectionName): number {
	return ANOMALY_DIRECTION_NAMES.indexOf(value);
}

/** Matches `NotificationChannelModels.cs`'s `NotificationChannelType` member order. Unlike `AlertConditionKindName` above, this one *is* MemoryPack-TS-generated (`#lib/generated/memorypack/NotificationChannelType.ts`) - this plain string/int converter pair exists anyway so `notification-channels-api.ts`'s plain `NotificationChannel`/`NotificationChannelRequest` interfaces can carry a readable string union, same "plain type at the app boundary, generated numeric enum only at the wire boundary" convention `thresholdComparatorToString`/`FromString` already set for a generated enum. */
const NOTIFICATION_CHANNEL_TYPE_NAMES = ['Webhook', 'Telegram', 'Email', 'PagerDuty', 'Teams', 'Discord', 'Jira', 'IncidentIo', 'JsmOps'] as const;

export type NotificationChannelTypeName = (typeof NOTIFICATION_CHANNEL_TYPE_NAMES)[number];

export function notificationChannelTypeToString(value: number): NotificationChannelTypeName {
	return NOTIFICATION_CHANNEL_TYPE_NAMES[value];
}

export function notificationChannelTypeFromString(value: NotificationChannelTypeName): number {
	return NOTIFICATION_CHANNEL_TYPE_NAMES.indexOf(value);
}

/** Matches `AlertModels.cs`'s `MetricAlertAggregation` member order. Not itself MemoryPack-TS-generated - same reason as `AlertConditionKindName` above (`MetricAlertCondition` nests `MetricFilter`, itself ungenerated). */
const METRIC_ALERT_AGGREGATION_NAMES = ['Value', 'Count', 'Sum', 'P50', 'P75', 'P90', 'P95', 'P99', 'MaxApprox', 'Last', 'Min', 'Max'] as const;

export type MetricAlertAggregationName = (typeof METRIC_ALERT_AGGREGATION_NAMES)[number];

export function metricAlertAggregationToString(value: number): MetricAlertAggregationName {
	return METRIC_ALERT_AGGREGATION_NAMES[value];
}

export function metricAlertAggregationFromString(value: MetricAlertAggregationName): number {
	return METRIC_ALERT_AGGREGATION_NAMES.indexOf(value);
}

/** Matches `PipelineRuleModels.cs`'s `RuleActionKind` member order. Unlike `AlertConditionKindName` above, this one *is* MemoryPack-TS-generated (`#lib/generated/memorypack/RuleActionKind.ts`) - this plain string/int converter pair exists anyway so `pipeline-rules-api.ts`'s plain `PipelineRuleAction` interface can carry a readable string union, same "plain type at the app boundary, generated numeric enum only at the wire boundary" convention `notificationChannelTypeToString`/`FromString` already set. */
const RULE_ACTION_KIND_NAMES = ['ExtractRegex', 'RedactRegex', 'ParseJson', 'GeoIp'] as const;

export type RuleActionKindName = (typeof RULE_ACTION_KIND_NAMES)[number];

export function ruleActionKindToString(value: number): RuleActionKindName {
	return RULE_ACTION_KIND_NAMES[value];
}

export function ruleActionKindFromString(value: RuleActionKindName): number {
	return RULE_ACTION_KIND_NAMES.indexOf(value);
}

/** Matches `SpanFilter.cs`'s `SpanAttributeBag` member order. Not itself MemoryPack-TS-generated - see `SavedViewPageTypeName`'s comment for why (`SpanAttributeFilter`, its only consumer, is hand-written). */
const SPAN_ATTRIBUTE_BAG_NAMES = ['Span', 'Resource', 'Scope'] as const;

export type SpanAttributeBagName = (typeof SPAN_ATTRIBUTE_BAG_NAMES)[number];

export function spanAttributeBagToString(value: number): SpanAttributeBagName {
	return SPAN_ATTRIBUTE_BAG_NAMES[value];
}

export function spanAttributeBagFromString(value: SpanAttributeBagName): number {
	return SPAN_ATTRIBUTE_BAG_NAMES.indexOf(value);
}

/** Matches `SpanFilter.cs`'s `SpanAttributeFilterOperator` member order. Not itself MemoryPack-TS-generated - same reasoning `SpanAttributeBagName` gives (`SpanAttributeFilter`, its only consumer, is hand-written). `Regex`/`NotRegex`/`In`/`NotIn`/`GreaterThan`/`GreaterThanOrEqual`/`LessThan`/`LessThanOrEqual` are appended, matching the C# enum's own append-only ordinal-stability requirement. */
const SPAN_ATTRIBUTE_FILTER_OPERATOR_NAMES = ['Equals', 'NotEquals', 'Exists', 'Absent', 'Regex', 'NotRegex', 'In', 'NotIn', 'GreaterThan', 'GreaterThanOrEqual', 'LessThan', 'LessThanOrEqual'] as const;

export type SpanAttributeFilterOperatorName = (typeof SPAN_ATTRIBUTE_FILTER_OPERATOR_NAMES)[number];

export function spanAttributeFilterOperatorToString(value: number): SpanAttributeFilterOperatorName {
	return SPAN_ATTRIBUTE_FILTER_OPERATOR_NAMES[value];
}

export function spanAttributeFilterOperatorFromString(value: SpanAttributeFilterOperatorName): number {
	return SPAN_ATTRIBUTE_FILTER_OPERATOR_NAMES.indexOf(value);
}

/** Matches `ResourceGraphDto.cs`'s `ResourceState` member order. Not itself MemoryPack-TS-generated - see `SavedViewPageTypeName`'s comment for why (`ResourceNodeDto`, its only consumer, is hand-written - its `Urls: IReadOnlyList<string>` member alone blocks `[GenerateTypeScript]`, same reasoning as `PipelineServiceBreakdown.ts`). */
const RESOURCE_STATE_NAMES = ['Unknown', 'Running', 'Exited', 'Restarting', 'Paused'] as const;

export type ResourceStateName = (typeof RESOURCE_STATE_NAMES)[number];

export function resourceStateToString(value: number): ResourceStateName {
	return RESOURCE_STATE_NAMES[value];
}

export function resourceStateFromString(value: ResourceStateName): number {
	return RESOURCE_STATE_NAMES.indexOf(value);
}

/** Matches `ResourceGraphDto.cs`'s `ResourceHealth` member order. */
const RESOURCE_HEALTH_NAMES = ['Starting', 'Healthy', 'Unhealthy'] as const;

export type ResourceHealthName = (typeof RESOURCE_HEALTH_NAMES)[number];

export function resourceHealthToString(value: number): ResourceHealthName {
	return RESOURCE_HEALTH_NAMES[value];
}

export function resourceHealthFromString(value: ResourceHealthName): number {
	return RESOURCE_HEALTH_NAMES.indexOf(value);
}

/** Matches `LogAggregateRequest.cs`'s `LogAggregateGroupBy` member order. Not itself MemoryPack-TS-generated - see `SavedViewPageTypeName`'s comment for why (`LogAggregateRequest`, its only consumer, is hand-written - it nests `LogFilter`). */
const LOG_AGGREGATE_GROUP_BY_NAMES = ['None', 'Service', 'Level', 'Attribute', 'Scope', 'BodyJson'] as const;

export type LogAggregateGroupByName = (typeof LOG_AGGREGATE_GROUP_BY_NAMES)[number];

export function logAggregateGroupByToString(value: number): LogAggregateGroupByName {
	return LOG_AGGREGATE_GROUP_BY_NAMES[value];
}

export function logAggregateGroupByFromString(value: LogAggregateGroupByName): number {
	return LOG_AGGREGATE_GROUP_BY_NAMES.indexOf(value);
}

/** Matches `LogQlQueryRequest.cs`'s `LogQlResultKind` member order. Not itself MemoryPack-TS-generated - see `SavedViewPageTypeName`'s comment for why (`LogQlQueryResponse`, its only consumer, is hand-written - it nests `LogEventDto`/`LogAggregateBucket`). */
const LOG_QL_RESULT_KIND_NAMES = ['Count', 'Series', 'Rows', 'Table'] as const;

export type LogQlResultKindName = (typeof LOG_QL_RESULT_KIND_NAMES)[number];

export function logQlResultKindToString(value: number): LogQlResultKindName {
	return LOG_QL_RESULT_KIND_NAMES[value];
}

export function logQlResultKindFromString(value: LogQlResultKindName): number {
	return LOG_QL_RESULT_KIND_NAMES.indexOf(value);
}

/** Matches `MetricModels.cs`'s `MetricHavingOperator` member order. Not itself MemoryPack-TS-generated - same reasoning `AlertConditionKindName` gives (`MetricQueryRequest`, its only consumer, is hand-written - it nests `MetricFilter`). */
const METRIC_HAVING_OPERATOR_NAMES = ['GreaterThan', 'GreaterThanOrEqual', 'LessThan', 'LessThanOrEqual', 'Equal', 'NotEqual'] as const;

export type MetricHavingOperatorName = (typeof METRIC_HAVING_OPERATOR_NAMES)[number];

export function metricHavingOperatorToString(value: number): MetricHavingOperatorName {
	return METRIC_HAVING_OPERATOR_NAMES[value];
}

export function metricHavingOperatorFromString(value: MetricHavingOperatorName): number {
	return METRIC_HAVING_OPERATOR_NAMES.indexOf(value);
}

/** Matches `LogAttributeValuesRequest.cs`'s `LogValuesField` member order (append-only). Only sent, never read back, so no `ToString` direction. */
const LOG_VALUES_FIELD_NAMES = ['Attribute', 'Service', 'Severity', 'BodyJsonPath', 'BodyJsonValue'] as const;

export type LogValuesFieldName = (typeof LOG_VALUES_FIELD_NAMES)[number];

export function logValuesFieldFromString(value: LogValuesFieldName): number {
	return LOG_VALUES_FIELD_NAMES.indexOf(value);
}

/** Matches `SpanAttributeValuesRequest.cs`'s `SpanValuesField` member order (append-only) - same send-only shape as `LogValuesFieldName`. */
const SPAN_VALUES_FIELD_NAMES = ['Attribute', 'Service', 'Status', 'Kind', 'Name', 'DurationBucket'] as const;

export type SpanValuesFieldName = (typeof SPAN_VALUES_FIELD_NAMES)[number];

export function spanValuesFieldFromString(value: SpanValuesFieldName): number {
	return SPAN_VALUES_FIELD_NAMES.indexOf(value);
}

/** Matches `MaintenanceWindowModels.cs`'s `MaintenanceWindowRecurrence` member order. Hand-coded ordinal mapping, like `IngestionProtocol` above - no generated type references it. */
const MAINTENANCE_WINDOW_RECURRENCE_NAMES = ['None', 'Daily', 'Weekly'] as const;

export type MaintenanceWindowRecurrenceName = (typeof MAINTENANCE_WINDOW_RECURRENCE_NAMES)[number];

export function maintenanceWindowRecurrenceToString(value: number): MaintenanceWindowRecurrenceName {
	return MAINTENANCE_WINDOW_RECURRENCE_NAMES[value];
}

export function maintenanceWindowRecurrenceFromString(value: MaintenanceWindowRecurrenceName): number {
	return MAINTENANCE_WINDOW_RECURRENCE_NAMES.indexOf(value);
}

/** Matches `TraceFunnelModels.cs`'s `TraceFunnelOutcome` member order. Hand-coded - its only consumer, `TraceFunnelTracesRequest`, is hand-written. */
const TRACE_FUNNEL_OUTCOME_NAMES = ['Reached', 'Dropped', 'Errored'] as const;

export type TraceFunnelOutcomeName = (typeof TRACE_FUNNEL_OUTCOME_NAMES)[number];

export function traceFunnelOutcomeFromString(value: TraceFunnelOutcomeName): number {
	return TRACE_FUNNEL_OUTCOME_NAMES.indexOf(value);
}
