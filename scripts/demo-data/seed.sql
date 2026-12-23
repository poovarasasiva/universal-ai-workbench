-- FICTIONAL demo data for tenant "acme". Re-runnable: replaces its own rows; the audit trail is append-only,
-- so audit rows are only added for days that have none yet.
-- Demo rows are recognisable: run ids start de300000-, audit correlation ids start demo-,
-- token usage users start demo-. No row is Pending or Running, so the worker never claims one.
\set ON_ERROR_STOP on
BEGIN;

DELETE FROM "ApprovalVotes" WHERE "ApprovalId" IN (SELECT "Id" FROM "Approvals" WHERE "WorkflowExecutionId"::text LIKE 'de300000-%');
DELETE FROM "Approvals" WHERE "WorkflowExecutionId"::text LIKE 'de300000-%';
DELETE FROM "CapabilityExecutions" WHERE "WorkflowExecutionId"::text LIKE 'de300000-%';
DELETE FROM "WorkflowSteps" WHERE "WorkflowExecutionId"::text LIKE 'de300000-%';
DELETE FROM "WorkflowExecutions" WHERE "Id"::text LIKE 'de300000-%';
DELETE FROM "TokenUsage" WHERE "TenantId" = 'acme' AND "UserId" LIKE 'demo-%';

-- n, workflow, status (2 waiting, 3 done, 4 failed, 5 cancelled), stop reason, minutes ago, seconds taken, input, result, error
CREATE TEMP TABLE d_runs(n int, wf text, status int, stop int, ago int, secs int, input text, result text, error text) ON COMMIT DROP;
INSERT INTO d_runs VALUES
 (1,'incident-investigation',3,0,35,94,'Why did Acme Industrial API clients start receiving 401 errors?',
  E'[Demo data] Root cause: the rotated certificate chain was published without its intermediate certificate (INC-2001).\n\nEvidence\n- 401 bursts began with the auth-service certificate rotation\n- Clients that pin the full chain failed the TLS handshake\n\nAction taken: the full chain was republished and the cached bundle invalidated.\nConfidence: high.',NULL),
 (2,'order-status',3,0,110,21,'Where is order ORD-1002 and when will it arrive?',
  '[Demo data] Order ORD-1002 has shipped with DPD (tracking DPD-88213004). It is estimated to arrive in about three days.',NULL),
 (3,'knowledge-rag',3,0,260,33,'How quickly must a critical incident be escalated?',
  '[Demo data] A critical incident must be escalated to the on-call engineering manager within 15 minutes of detection [1].',NULL),
 (4,'deep-research',4,5,420,48,'Research current best practice for rotating TLS certificates without client downtime.',NULL,
  '[Demo data] Web search is not configured for this deployment (Research provider is "none"), so no sources could be collected.'),
 (5,'order-status',3,0,1500,18,'What is the status of order ORD-1001?',
  '[Demo data] Order ORD-1001 was delivered by DHL (tracking DHL-4411900237).',NULL),
 (6,'general-assistant',5,1,1700,12,'Summarise every incident from the last quarter.',NULL,NULL),
 (7,'incident-investigation',3,0,2950,128,'Investigate the order processing timeouts reported by Fabrikam Logistics.',
  '[Demo data] A batch import saturated the database connection pool (INC-2002). Batch imports are now rate-limited and the pool ceiling was raised.',NULL),
 (8,'order-action',5,2,4400,40,'Cancel order ORD-1004, the customer no longer needs it.',NULL,NULL),
 (9,'goal',4,5,5800,210,'Prepare a weekly risk summary for enterprise customers.',NULL,
  '[Demo data] The run reached its time limit of 300 seconds before the summary was complete.'),
 (10,'order-action',2,0,12,9,'Cancel order ORD-1003, the customer ordered the wrong part number.',NULL,NULL),
 (11,'order-action',2,0,75,11,'Cancel order ORD-1002, Acme asked to consolidate it into a later shipment.',NULL,NULL);

INSERT INTO "WorkflowExecutions" ("Id","TenantId","WorkflowName","CorrelationId","RequestedBy","RequestedByRoles","Status","StopReason",
  "Input","Result","Error","StartedAt","CompletedAt","CreatedAt","UpdatedAt","StepCount","ToolCallCount","InputTokens","OutputTokens","Attempts","Abandoned")
SELECT ('de300000-0000-4000-8000-'||lpad(n::text,12,'0'))::uuid, 'acme', wf, 'demo-run-'||n, 'alice', 'Admin', status, stop,
  input, result, error, t, CASE WHEN status = 2 THEN NULL ELSE t + make_interval(secs => secs) END, t, t + make_interval(secs => secs),
  0, CASE WHEN n IN (4,6) THEN 0 ELSE 1 END, 900 + n * 137, 180 + n * 29, 1, false
FROM (SELECT *, now() - make_interval(mins => ago) AS t FROM d_runs) r;

CREATE TEMP TABLE d_steps(n int, seq int, actor text, name text, status text, tool text, ms int, summary text) ON COMMIT DROP;
INSERT INTO d_steps VALUES
 (1,1,'PlannerAgent','Plan investigation','completed',NULL,8200,'Planned: find related incidents, compare timelines, state the cause.'),
 (1,2,'CapabilityInvoker','Search incidents','completed','search_incidents',420,'Found INC-2001 on auth-service.'),
 (1,3,'AnalystAgent','Correlate evidence','completed',NULL,41800,'Failures line up with the certificate rotation.'),
 (1,4,'ReportAgent','Write findings','completed',NULL,43100,'Findings written with high confidence.'),
 (2,1,'IntentAgent','Identify order','completed',NULL,7400,'Order code ORD-1002.'),
 (2,2,'CapabilityInvoker','Look up order status','completed','get_order_status',160,'Shipped with DPD.'),
 (2,3,'ReportAgent','Write answer','completed',NULL,12900,'Answer written.'),
 (3,1,'Retriever','Search documents','completed',NULL,640,'Matched the incident escalation policy.'),
 (3,2,'AnswerAgent','Write cited answer','completed',NULL,31900,'Answer cites one passage.'),
 (4,1,'PlannerAgent','Plan research','completed',NULL,11200,'Planned three search queries.'),
 (4,2,'CapabilityInvoker','Search the web','failed','web_search',90,'No search provider is configured.'),
 (5,1,'IntentAgent','Identify order','completed',NULL,6100,'Order code ORD-1001.'),
 (5,2,'CapabilityInvoker','Look up order status','completed','get_order_status',140,'Delivered.'),
 (5,3,'ReportAgent','Write answer','completed',NULL,10800,'Answer written.'),
 (6,1,'PlannerAgent','Plan the summary','completed',NULL,11900,'Cancelled by the requester after planning.'),
 (7,1,'PlannerAgent','Plan investigation','completed',NULL,9100,'Planned the investigation.'),
 (7,2,'CapabilityInvoker','Search incidents','completed','search_incidents',380,'Found INC-2002 on order-service.'),
 (7,3,'AnalystAgent','Correlate evidence','completed',NULL,62000,'Connection pool saturation during a batch import.'),
 (7,4,'ReportAgent','Write findings','completed',NULL,55300,'Findings written.'),
 (8,1,'IntentAgent','Identify requested change','completed',NULL,8800,'Identified a cancellation request for ORD-1004.'),
 (8,2,'CapabilityInvoker','Cancel order','completed','cancel_order',120,'Awaiting human approval; nothing has been changed.'),
 (9,1,'PlannerAgent','Plan the report','completed',NULL,14800,'Planned four sub-tasks.'),
 (9,2,'CapabilityInvoker','Search customers','completed','search_customers',310,'Found enterprise customers.'),
 (9,3,'AnalystAgent','Summarise risk','failed',NULL,194000,'Time limit reached.'),
 (10,1,'IntentAgent','Identify requested change','completed',NULL,8600,'Identified a cancellation request for ORD-1003.'),
 (10,2,'CapabilityInvoker','Cancel order','completed','cancel_order',130,'Awaiting human approval; nothing has been changed.'),
 (11,1,'IntentAgent','Identify requested change','completed',NULL,9900,'Identified a cancellation request for ORD-1002.'),
 (11,2,'CapabilityInvoker','Cancel order','completed','cancel_order',140,'Awaiting human approval; nothing has been changed.');

INSERT INTO "WorkflowSteps" ("Id","WorkflowExecutionId","Sequence","Actor","Name","Status","Summary","Tool","DurationMs","StartedAt","CompletedAt")
SELECT ('de300000-0000-4000-9000-'||lpad((n*100+seq)::text,12,'0'))::uuid, e."Id", seq, actor, name, s.status, summary, tool, ms,
  e."StartedAt" + make_interval(secs => (seq-1)*2), e."StartedAt" + make_interval(secs => (seq-1)*2 + ms/1000.0)
FROM d_steps s JOIN "WorkflowExecutions" e ON e."Id" = ('de300000-0000-4000-8000-'||lpad(s.n::text,12,'0'))::uuid;

UPDATE "WorkflowExecutions" e SET "StepCount" = (SELECT count(*) FROM "WorkflowSteps" s WHERE s."WorkflowExecutionId" = e."Id")
WHERE e."Id"::text LIKE 'de300000-%';

-- Approvals. Arguments are canonical JSON (keys sorted), hashed exactly as the API hashes them.
-- n, order, reason, status (0 pending, 2 rejected)
INSERT INTO "Approvals" ("Id","WorkflowExecutionId","TenantId","CapabilityName","Risk","Arguments","ArgumentsHash","Rationale","ExpectedEffect",
  "Status","DecidedBy","DecisionReason","RequestedAt","DecidedAt","ExpiresAt","ApprovalsRequired","ApproverRole","RequestedBy","TimeoutAction")
SELECT ('de300000-0000-4000-a000-'||lpad(n::text,12,'0'))::uuid, ('de300000-0000-4000-8000-'||lpad(n::text,12,'0'))::uuid,
  'acme','cancel_order',2, args, encode(sha256(convert_to(args,'UTF8')),'hex'), reason,
  'Order '||code||' will be cancelled and will not be fulfilled. (Demo data)',
  status, CASE WHEN status = 2 THEN 'demo-priya' END, CASE WHEN status = 2 THEN 'Order already failed; nothing to cancel.' END,
  now() - make_interval(mins => ago), CASE WHEN status = 2 THEN now() - make_interval(mins => ago - 30) END,
  now() + interval '30 days', 1, 'Admin', 'alice', 0
FROM (SELECT *, '{"orderCode":"'||code||'","reason":"'||reason||'"}' AS args FROM (VALUES
  (8,'ORD-1004','the customer no longer needs it',2,4400),
  (10,'ORD-1003','the customer ordered the wrong part number',0,12),
  (11,'ORD-1002','Acme asked to consolidate it into a later shipment',0,75)) v(n,code,reason,status,ago)) a;

-- Audit trail: 14 days of activity. Deterministic, so re-runs look the same.
CREATE TEMP TABLE d_tools(k int, tool text, risk int) ON COMMIT DROP;
INSERT INTO d_tools VALUES (0,'get_order_status',0),(1,'search_incidents',0),(2,'get_customer',0),(3,'search_customers',0),
 (4,'get_order_status',0),(5,'get_customer_orders',0),(6,'search_orders',0),(7,'remember',1),(8,'search_incidents',0),(9,'cancel_order',2),(10,'web_search',0);

INSERT INTO "AuditRecords" ("Id","CorrelationId","TenantId","UserId","Action","Resource","Tool","Risk","Result","ReasonCode","TimestampUtc")
SELECT gen_random_uuid(), 'demo-audit-'||to_char((now() AT TIME ZONE 'UTC')::date - d, 'YYYYMMDD')||'-'||i, 'acme', (ARRAY['alice','demo-bob','demo-priya'])[1 + (i + d) % 3],
  t.tool, NULL, t.tool, t.risk, r.result,
  CASE r.result WHEN 'denied' THEN 'capability.forbidden' WHEN 'failed' THEN 'capability.failed' END,
  CASE WHEN d = 0
       THEN date_trunc('day', now(), 'UTC') + (now() - date_trunc('day', now(), 'UTC')) * (i::float / 27)
       ELSE date_trunc('day', now(), 'UTC') - make_interval(days => d) + make_interval(mins => 480 + (i * 37 + d * 13) % 600) END
FROM generate_series(0,13) d
CROSS JOIN LATERAL generate_series(1, CASE WHEN d = 0 THEN 26 ELSE 8 + (d * 7) % 17 END) i
JOIN d_tools t ON t.k = (i * 3 + d * 5) % 11
CROSS JOIN LATERAL (SELECT CASE WHEN t.tool = 'cancel_order' THEN 'approval_required'
  WHEN t.tool = 'web_search' THEN 'failed' WHEN (i * 5 + d) % 19 = 0 THEN 'denied' ELSE 'succeeded' END AS result) r
WHERE NOT EXISTS (SELECT 1 FROM "AuditRecords" a WHERE a."CorrelationId" = 'demo-audit-'||to_char((now() AT TIME ZONE 'UTC')::date - d, 'YYYYMMDD')||'-'||i);

-- Token usage for two fictional colleagues. Cost stays zero: local models are unpriced.
INSERT INTO "TokenUsage" ("TenantId","UserId","UsageDate","InputTokens","OutputTokens","TotalTokens","Cost","UpdatedAt")
SELECT 'acme', u.name, (now() AT TIME ZONE 'UTC')::date - d, inp, outp, inp + outp, 0, now()
FROM generate_series(0,13) d
CROSS JOIN (VALUES ('demo-bob',1),('demo-priya',2)) u(name,m)
CROSS JOIN LATERAL (SELECT 4000 + ((d * 7919 + u.m * 3571) % 21000) AS inp, 900 + ((d * 1543 + u.m * 911) % 5200) AS outp) x;

COMMIT;
