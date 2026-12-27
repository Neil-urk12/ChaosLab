// Response shapes of the backend dashboard queries (Backend/Features/Projects).

export type TestRunStatus = 'Queued' | 'Running' | 'Completed' | 'PartiallyCompleted' | 'Failed' | 'Cancelled';
export type ResiliencePattern =
	| 'Retry' | 'Timeout' | 'CircuitBreaker' | 'Fallback' | 'Idempotency'
	| 'RateLimit' | 'AuthenticationFailure' | 'ResponseValidation' | 'DependencyFailure';
// ScoringCategory in the backend; the labels are in findings.ts. Weights and scores come stored from the backend
// (Scorer.cs) and are never worked out here.
export type ScoringCategory =
	| 'Timeout' | 'Retry' | 'GracefulDegradation' | 'RateLimit' | 'Idempotency'
	| 'AuthenticationFailure' | 'ResponseValidation' | 'DependencyFailure';
export type CategoryScore = { category: ScoringCategory; weight: number; score: number | null; findings: number; inconclusive: number };
export type ProjectRole = 'Owner' | 'Editor' | 'Viewer';

export type TestRunRow = {
	id: string;
	projectId: string;
	projectName: string;
	environmentName: string;
	status: TestRunStatus;
	completedScenarios: number;
	totalScenarios: number;
	requestedBy: string;
	createdAt: string;
	startedAt: string | null;
	completedAt: string | null;
	score: number | null;
	failedFindings: number;
};

export type FindingRow = {
	id: string;
	projectId: string;
	projectName: string;
	httpMethod: string;
	path: string;
	pattern: ResiliencePattern;
	summary: string;
	createdAt: string;
};

export type Overview = {
	projectCount: number;
	endpointCount: number;
	runsLast7Days: number;
	runsPrevious7Days: number;
	averageScore: number | null;
	previousAverageScore: number | null;
	scoredRunsLast30Days: number;
	failedFindingCount: number;
	scoreTrend: { completedAt: string; score: number }[];
	findings: FindingRow[];
	recentRuns: TestRunRow[];
	recentProjects: {
		id: string;
		name: string;
		description: string | null;
		baseUrl: string | null;
		latestScore: number | null;
		lastRunAt: string | null;
		failedFindings: number;
	}[];
};

export type ProjectListRow = {
	id: string;
	name: string;
	description: string | null;
	createdAt: string;
	updatedAt: string;
	environmentName: string | null;
	baseUrl: string | null;
	scenarioCount: number;
	lastRunAt: string | null;
	latestScore: number | null;
};

export type ProjectDetail = {
	id: string;
	name: string;
	description: string | null;
	defaultEnvironment: { name: string; baseUrl: string } | null;
	endpointCount: number;
	scenarioCount: number;
	completedRunCount: number;
	failedFindingCount: number;
	latest: {
		runId: string;
		completedAt: string;
		score: number;
		previousScore: number | null;
		// The run's stored category scores; null for a run scored before they were stored.
		breakdown: CategoryScore[] | null;
	} | null;
	spec: { title: string | null; openApiVersion: string; importedAt: string } | null;
	members: { userId: string; displayName: string; role: ProjectRole }[];
	findings: FindingRow[];
	recentRuns: TestRunRow[];
};

// Backend/Features/ApiSpecs
export type EndpointTesting = 'Included' | 'Excluded' | 'NeverTest';
export type SpecSource = 'Paste' | 'FileUpload' | 'Url';

export type SpecIssue = { severity: 'Error' | 'Warning'; location: string; message: string };

export type SpecImportReport = {
	filename: string | null;
	openApiVersion: string | null;
	operationCount: number;
	issues: SpecIssue[];
	// Scenarios the new spec has after a re-import sync; absent when none were synced.
	scenarios?: number | null;
};

export type SpecEndpoint = {
	id: string;
	httpMethod: string;
	path: string;
	operationId: string | null;
	tag: string | null;
	security: string[];
	requestBody: string | null;
	responses: string[];
	scenarioCount: number;
	testing: EndpointTesting;
	change: 'New' | 'Modified' | null;
	// What the runner can fill: path, query and required header parameters (generated ones need no value) and the JSON or form body.
	// An optional query parameter (required: false) is sent only when a value is saved for it.
	inputs: { key: string; in: string; name: string; example: string | null; generated: boolean; required: boolean }[];
	body: { contentType: string; schema: unknown; required: boolean; hasExample: boolean } | null;
	// Saved test values, sent ahead of the spec's examples.
	saved: { parameters?: Record<string, string>; body?: unknown } | null;
	// What the runner still can't fill, e.g. 'path parameter "id"' or 'request body'.
	missing: string[];
};

export type ApiSpecDetail = {
	id: string;
	title: string | null;
	openApiVersion: string;
	filename: string | null;
	sourceType: SpecSource;
	sourceUrl: string | null;
	importedAt: string;
	importedBy: string;
	securitySchemes: { name: string; type: string; global: boolean }[];
	endpoints: SpecEndpoint[];
	changes: { added: number; modified: number; removed: string[] } | null;
	// components.schemas, which body schemas $ref.
	schemas: Record<string, unknown> | null;
};

// Backend/Features/Scenarios
export type ScenarioType =
	| 'Baseline'
	| 'Latency'
	| 'ServerErrorStorm'
	| 'Throttle429'
	| 'TimeoutDrop'
	| 'MalformedJson'
	| 'EmptyResponse'
	| 'SlowDrip'
	| 'AuthExpiry'
	| 'DnsFailure'
	| 'DuplicateRequest';

export type InvariantType =
	| 'StatusCodeIn'
	| 'FieldEquals'
	| 'FieldNotBelow'
	| 'MaxRecordsAfterDuplicates'
	| 'MaxDurationMs'
	| 'HeaderPresent';

export type Invariant = {
	type: InvariantType;
	params: { codes?: number[]; path?: string; value?: string; min?: number; max?: number; ms?: number; name?: string };
	readBack?: { method: 'GET'; path: string };
};

export type Scenario = {
	id: string;
	endpointId: string;
	httpMethod: string;
	path: string;
	operationId: string | null;
	type: ScenarioType;
	parameters: Record<string, string | number>;
	reason: string;
	enabled: boolean;
	invariants: Invariant[];
};

export type ScenarioList = { endpointCount: number; scenarios: Scenario[] };

// Backend/Features/Environments
export type EnvironmentKind = 'Development' | 'Test' | 'Staging' | 'ProductionMirror';
export type AuthType = 'None' | 'Bearer' | 'ApiKey' | 'Basic';

export type TargetSettings = {
	id: string;
	name: string;
	baseUrl: string;
	kind: EnvironmentKind;
	requestTimeoutSeconds: number;
	verifyTls: boolean;
	authorizedBy: string | null;
	authorizedAt: string | null;
	dependencyUrl: string | null;
	// Owners and editors only: the key in the simulator route's path.
	simulatorToken: string | null;
	// "METHOD /path" that resets the target's test data before a run and before each step of a write.
	resetRequest: string | null;
};

export type Credential = {
	authType: AuthType;
	label: string | null;
	hint: string | null;
	username: string | null;
	validatedAt: string | null;
	valid: boolean | null;
	validation: string | null;
	// Optional extras for Authentication Expiry, shown by their last 4 characters.
	expiredHint: string | null;
	forbiddenHint: string | null;
	forbiddenUsername: string | null;
};

export type SecurityScheme = {
	name: string;
	inSpec: boolean;
	type: string;
	httpScheme: string | null;
	in: string | null;
	parameterName: string | null;
	operations: string[];
	credential: Credential | null;
};

export type GlobalHeader = { id: string; name: string; value: string | null; secret: boolean; hint: string | null; appliesTo: string[] };

export type EnvironmentSettings = {
	target: TargetSettings | null;
	specServers: string[];
	schemes: SecurityScheme[];
	headers: GlobalHeader[];
};

// Backend/Features/TestRuns
export type RunHistoryRow = {
	id: string;
	number: number;
	environmentName: string;
	status: TestRunStatus;
	completedScenarios: number;
	totalScenarios: number;
	// Also counted in completedScenarios.
	failedScenarios: number;
	endpointsTested: number;
	requestedBy: string;
	createdAt: string;
	startedAt: string | null;
	completedAt: string | null;
	score: number | null;
	previousScore: number | null;
	scoringVersion: string;
	failureMessage: string | null;
	evidenceCoverage: number | null;
};

export type RunHistoryPage = {
	total: number;
	matched: number;
	page: number;
	pageSize: number;
	environments: string[];
	scoringVersions: string[];
	runs: RunHistoryRow[];
};

// GET /projects/{id}/runs/preflight. Blockers stop a run from being created; credential problems are warnings.
export type RunPreflight = {
	target: { name: string; baseUrl: string; kind: EnvironmentKind; authorized: boolean; resetRequest: string | null } | null;
	reachability: { reachable: boolean; status: number | null; error: string | null; elapsedMs: number } | null;
	credentials: { scheme: string; configured: boolean; valid: boolean | null; validation: string | null; validatedAt: string | null }[];
	spec: { openApiVersion: string; operationCount: number; neverTestCount: number } | null;
	scoringVersion: string;
	blockers: string[];
	// Included scenarios the runner will skip for a gap in the settings; a run with one is not scored.
	skips: { scenarioId: string; reason: string }[];
	// Included endpoints whose request can't be built; their scenarios fail, so a run with one is not scored either.
	unfillable: { endpointId: string; reason: string }[];
};

export type ObservationOutcome =
	| 'Forwarded'
	| 'SyntheticResponse'
	| 'ModifiedResponse'
	| 'Dropped'
	| 'Timeout'
	| 'ConnectionError';

export type TimelineEvent = {
	// The observation's id, for its stored evidence (ObservationDetail).
	id: string;
	attemptNo: number;
	requestMethod: string;
	requestPath: string;
	startedAt: string;
	durationMs: number | null;
	clientStatusCode: number | null;
	upstreamStatusCode: number | null;
	outcomeType: ObservationOutcome;
	errorType: string | null;
	// The runner's step for this request; null when it was not recorded.
	phase: 'baseline' | 'fault' | 'recovery' | 'readBack' | null;
};

// Backend/Features/TestRuns/GetObservation: one request's stored evidence, secrets redacted and cookies dropped.
export type ObservationDetail = {
	id: string;
	completedAt: string | null;
	requestBytes: number | null;
	responseBytes: number | null;
	// headers and body are the target's own answer (body: its first 16 KB); clientHeaders and clientBody are what a fault
	// made the runner see instead. The other keys are the scenario's own (delayMs, mode, credential, dependencyCalls, ...).
	metadata: Record<string, unknown>;
};

export type RunTimeline = {
	executionId: string;
	httpMethod: string;
	path: string;
	scenarioType: ScenarioType;
	outcome: 'Passed' | 'Failed' | 'Inconclusive' | 'Degraded' | 'NotApplicable' | null;
	failureReason: string | null;
	completedAt: string | null;
	events: TimelineEvent[];
};

export type RunDetail = {
	id: string;
	number: number;
	status: TestRunStatus;
	environmentName: string;
	requestedBy: string;
	createdAt: string;
	startedAt: string | null;
	completedAt: string | null;
	completedScenarios: number;
	totalScenarios: number;
	skippedScenarios: number;
	score: number | null;
	// Stored when the run was scored; null (endpoints: empty) for a run without a stored breakdown.
	evidenceCoverage: number | null;
	categories: CategoryScore[] | null;
	endpoints: { httpMethod: string; path: string; score: number }[];
	scoringVersion: string;
	failureMessage: string | null;
	previous: { id: string; number: number; score: number } | null;
	timelines: RunTimeline[];
	// Failed and skipped executions grouped by reason, most frequent first.
	problems: { status: 'Failed' | 'Skipped'; reason: string | null; count: number }[];
	// Requests sent to the target, and those it answered with 401 or 403; Authentication Expiry is left out.
	requests: number;
	rejectedRequests: number;
	// Every execution in run order; set once the run has finished (live covers a running one).
	scenarios: FeedRow[] | null;
	// Set only while the run is Queued or Running.
	live: RunLive | null;
};

// Backend/Features/TestRuns/GetScenario: one execution of a run, any outcome. Its findings come from the findings query.
export type ScenarioDetail = {
	runId: string;
	runNumber: number;
	status: ScenarioExecutionStatus;
	startedAt: string | null;
	parameters: Record<string, string | number>;
	invariants: Invariant[];
	timeline: RunTimeline;
};

export type ScenarioExecutionStatus = 'Queued' | 'Running' | 'Completed' | 'Failed' | 'Skipped';

export type FeedRow = {
	executionId: string;
	httpMethod: string;
	path: string;
	scenarioType: ScenarioType;
	status: ScenarioExecutionStatus;
	outcome: 'Passed' | 'Failed' | 'Inconclusive' | 'Degraded' | 'NotApplicable' | null;
	failureReason: string | null;
	startedAt: string | null;
	completedAt: string | null;
	// Worst outcome first; empty until the evaluator has judged the execution.
	findings: { outcome: FindingOutcome; summary: string }[];
};

export type RunLive = {
	feed: FeedRow[];
	current: {
		executionId: string;
		parameters: Record<string, string | number>;
		invariants: Invariant[];
		events: TimelineEvent[];
	} | null;
};

// Backend/Features/Findings
export type FindingOutcome = 'Passed' | 'Degraded' | 'Failed' | 'Inconclusive' | 'NotApplicable';
export type Severity = 'Info' | 'Low' | 'Medium' | 'High' | 'Critical';

// Free-form JSONB written by the evaluator; every key is optional, so read it defensively.
export type FindingEvidence = {
	detail?: string;
	expected?: string;
	observed?: string;
	invariantViolated?: boolean;
	facts?: { label: string; value: string }[];
	interpretation?: { observed?: string; suggests?: string; notProven?: string };
};

export type RunFinding = {
	id: string;
	severity: Severity;
	outcome: FindingOutcome;
	pattern: ResiliencePattern;
	// Null only for a finding of a Baseline scenario, which is not scored.
	category: ScoringCategory | null;
	httpMethod: string;
	path: string;
	// Scenario execution that produced the finding; the run results page shows its timeline.
	executionId: string | null;
	// Catalog scenario of that execution; "Rerun failed" selects it on the new run page.
	scenarioId: string | null;
	scenarioType: ScenarioType | null;
	summary: string;
	evidence: FindingEvidence;
	recommendation: { title: string; text: string } | null;
};

export type FindingRunOption = { id: string; number: number; status: TestRunStatus; completedAt: string | null };

export type RunFindings = {
	runs: FindingRunOption[];
	run: FindingRunOption | null;
	findings: RunFinding[];
};

// Backend/Features/Reports/ListReports.cs: a run's stored PDF reports, newest version first.
export type ReportRow = { id: string; version: number; fileName: string; generatedAt: string; generatedBy: string | null };

// Backend/Features/Members
export type ProjectMemberRow = {
	userId: string;
	displayName: string;
	email: string | null;
	role: ProjectRole;
	joinedAt: string;
	removedAt: string | null;
	removedBy: string | null;
};

export type ProjectMembers = { yourRole: ProjectRole; members: ProjectMemberRow[]; removed: ProjectMemberRow[] };

export type MemberCandidate = { userId: string; displayName: string; email: string | null; role: ProjectRole | null };

// Backend/Features/Users/ListUsers.cs: every account that has not been deleted (SuperAdmin only).
export type UserRow = {
	id: string;
	userName: string;
	firstName: string;
	lastName: string;
	displayName: string;
	email: string | null;
	isSuperAdmin: boolean;
	disabled: boolean;
	mustChangePassword: boolean;
	createdAt: string;
};
