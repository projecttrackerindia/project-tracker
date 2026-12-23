#!/usr/bin/env bash
# Checks the import from the earlier site by itself: reads both databases again and compares them. Shares no code with the importer.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/verify-import.sh
# Changes nothing. Prints counts and short ids only: no names, no content. Exits 1 when anything is a PROBLEM.
# Run it straight after the import, before people start working in the new app.
# On a test machine: LOCAL=1 PSQL_OLD="psql -h localhost -U postgres -d old" PSQL_NEW="psql -h localhost -U postgres -d new" ./verify-import.sh
set -euo pipefail
IFS= read -r -d '' BODY <<'REMOTE' || true
set -euo pipefail
C=pt2-pt2-db-1
read -ra OLD <<<"${PSQL_OLD:-docker exec -i $C psql -U pt2 -d earlier}"
read -ra NEW <<<"${PSQL_NEW:-docker exec -i $C psql -U pt2 -d project_tracker}"
umask 077; W=$(mktemp -d); trap 'rm -rf "$W"' EXIT
old() { { echo "set default_transaction_read_only = on;"; cat; } | "${OLD[@]}" -XqAt -F ' ' -v ON_ERROR_STOP=1; }

# Text is compared by fingerprint, leaving out spaces and invisible characters. n() is the text that is fingerprinted.
WS='[\x01-\x20\x7f-\xa0\u1680\u2000-\u200a\u2028\u2029\u202a-\u202f\u205f\u2066-\u2069\u3000]'
MENTION='@\[([^\]\n]{1,100})\]\([0-9a-fA-F-]{36}\)'
n() { echo "regexp_replace(coalesce($1,''), E'${WS//\\/\\\\}+', '', 'g')"; }
m() { echo "regexp_replace(coalesce($1,''), '$MENTION', '@\\1', 'g')"; } # a mention without the id behind it
h() { echo "md5($(n "$1"))"; }
# Length in bytes after the clean-up every text gets (line ends, control characters, spaces at both ends). Encrypted text keeps this length.
bytes() { echo "octet_length(regexp_replace(regexp_replace(replace(replace($1,E'\\r\\n',E'\\n'),E'\\r',E'\\n'), E'[\\\\x01-\\\\x08\\\\x0b\\\\x0c\\\\x0e-\\\\x1f\\\\x7f-\\\\x9f\\\\u2028\\\\u2029\\\\u202d\\\\u202e\\\\u2066-\\\\u2069]', '', 'g'), E'^${WS//\\/\\\\}+|${WS//\\/\\\\}+\$', '', 'g'))"; }
E='md5(lower(btrim(u."Email")))' # a person is known by a fingerprint of the email address in both databases

# load NAME "columns" "query on the earlier database": a temporary table of ids, numbers and fingerprints next to the new data.
load() {
  local q; q=$(cat)
  echo "copy ($q) to stdout;" | tr '\n' ' ' | old > "$W/rows"
  { echo "create temp table $1 ($2);"; } >> "$W/create.sql"
  { echo "copy $1 from stdin;"; cat "$W/rows"; echo '\.'; } >> "$W/data.sql"
}

load o_ws "id uuid, type text, status text, deleted bool, created timestamptz, name_h text" <<<"select \"Id\",\"Type\",\"Status\",\"IsDeleted\",\"CreatedAt\",$(h '"Name"') from \"Tenants\""
load o_users "uid uuid, eh text, on_ bool" <<<"select u.\"Id\", $E, u.\"IsActive\" from \"Users\" u"
load o_people "ws uuid, uid uuid, role text, status text, boss uuid, own bool" <<'SQL'
select m."TenantId", m."UserId", m."Role", m."Status", m."ReportsToUserId", m."UserId"=t."OwnerUserId" from "TenantMembers" m join "Tenants" t on t."Id"=m."TenantId"
SQL
load o_projects "ws uuid, id uuid, deleted bool, name_h text, key text, st date, due date, budget numeric, archived bool, status text, lead uuid, d1 text, n1 int, d2 text, n2 int" <<SQL
select "TenantId","Id","IsDeleted",$(h '"Name"'),"Key","StartDate","DueDate","BudgetHours","ArchivedAt" is not null or "Status" in ('Archived','Cancelled'),"Status","OwnerId",
$(h '"Description"'),length($(n '"Description"')),$(h "$(m '"Description"')"),length($(n "$(m '"Description"')")) from "Projects"
SQL
load o_team "ws uuid, project uuid, uid uuid" <<<'select "TenantId","ProjectId","UserId" from "ProjectMembers"'
# What each task should look like in the new app, worked out here from the earlier product's own rules.
T="case when w.\"ItemType\"='Issue' and coalesce(w.\"Description\",'')='' then w.\"Details\" else w.\"Description\" end"
load o_tasks "ws uuid, id uuid, type text, kind text, deleted bool, project uuid, project_gone bool, num int, title_h text, want int, was text, prio int, prio_was text, assignee uuid, reporter uuid, st date, due date, est numeric, created timestamptz, done_at timestamptz, d1 text, n1 int, d2 text, n2 int, stage bool, note bool, note_n int, res bool, res_n int, sub_h text, sub_n int, res_h text, res_l int, note_h text, note_l int, due_time text, first_h text, first_n int" <<SQL
select w."TenantId", w."Id", w."ItemType", coalesce(w."Kind",''), w."IsDeleted", w."ScopeProjectId", coalesce(p."IsDeleted", w."ScopeProjectId" is not null), w."Number",
$(h "case when coalesce(s.\"Category\",w.\"Status\")='Cancelled' then 'Cancelled: ' else '' end || w.\"Title\""),
case when w."ItemType"='Task' then case s."Category" when 'Done' then 3 when 'Cancelled' then 3 when 'Active' then case when s."Name" ilike '%review%' then 2 else 1 end else 0 end
 else case w."Status" when 'Completed' then 3 when 'Resolved' then 3 when 'Cancelled' then 3 when 'Fixed' then 2 when 'InProgress' then 1 else 0 end end,
coalesce(s."Category", w."Status"), case w."Priority" when 'Low' then 0 when 'High' then 2 when 'Critical' then 2 else 1 end, w."Priority",
w."AssigneeId", w."ReporterId", w."StartDate", w."DueDate", w."EstimatedHours", w."CreatedAt", coalesce(w."CompletedAt", w."ResolvedAt"),
$(h "$T"), length($(n "$T")), $(h "$(m "$T")"), length($(n "$(m "$T")")),
g."Id" is not null, coalesce(w."LatestNote",'')<>'', length(coalesce(w."LatestNote",'')), coalesce(w."ResolutionNote",'')<>'', length(coalesce(w."ResolutionNote",'')),
(select $(h "z.\"Number\"||' '||z.\"Title\"") from "WorkItems" z where z."Id"=w."ParentTaskId" and not z."IsDeleted"), (select length($(n "z.\"Number\"||' '||z.\"Title\"")) from "WorkItems" z where z."Id"=w."ParentTaskId"), $(h "$(m 'w."ResolutionNote"')"), length($(n "$(m 'w."ResolutionNote"')")), $(h "$(m 'w."LatestNote"')"), length($(n "$(m 'w."LatestNote"')")), left(to_jsonb(w)->>'DueTime',5), case when w."ItemType"='Issue' and coalesce(w."Description",'')<>'' and coalesce(w."Details",'')<>'' and $(n 'w."Description"')<>$(n 'w."Details"') then $(h "$(m 'w."Details"')") end, length($(n "$(m 'w."Details"')"))
from "WorkItems" w left join "WorkflowStatuses" s on s."Id"=w."StatusId" and w."ItemType"='Task' left join "Projects" p on p."Id"=w."ScopeProjectId" left join "ProjectStages" g on g."Id"=w."StageId"
SQL
load o_check "ws uuid, task uuid, text_h text, done bool" <<<"select \"TenantId\",\"TaskId\",$(h '"Title"'),\"IsDone\" from \"ChecklistItems\""
load o_deps "ws uuid, task uuid, dep uuid, type text" <<<'select "TenantId","TaskId","DependsOnTaskId","Type" from "TaskDependencies"'
load o_stages "ws uuid, project uuid, id uuid, status text, planned bool, about bool, who uuid" <<<'select "TenantId","ProjectId","Id","Status","PlannedStart" is not null or "PlannedEnd" is not null, coalesce("Description",'"''"')<>'"''"', coalesce("AssigneeId","OwnerId") from "ProjectStages"'
load o_comments "ws uuid, id uuid, task uuid, uid uuid, created timestamptz, deleted bool, empty bool, b1 int, b2 int" <<SQL
select "TenantId","Id","WorkItemId","AuthorId","CreatedAt","IsDeleted",$(n '"Body"')='',$(bytes '"Body"'),$(bytes "$(m '"Body"')") from "WorkItemComments"
SQL
load o_conv "ws uuid, id uuid, type text, project uuid, created timestamptz" <<<'select "TenantId","Id","Type","ProjectId","CreatedAt" from "Conversations"'
load o_convp "ws uuid, conv uuid, uid uuid" <<<'select "TenantId","ConversationId","UserId" from "ConversationMembers"'
load o_msgs "ws uuid, id uuid, conv uuid, uid uuid, kind text, deleted bool, sealed bool, files bigint, empty bool, reply bool, created timestamptz, b1 int, b2 int, above uuid" <<SQL
select "TenantId","Id","ConversationId","SenderId","Kind","DeletedAt" is not null, coalesce("Cipher",'')<>'', files, $(n "full_body")='', "ThreadRootId" is not null or "ReplyToId" is not null, "CreatedAt",
$(bytes "full_body"), $(bytes "$(m "full_body")"), coalesce("ThreadRootId","ReplyToId")
from (select c.*, f.files, concat_ws(E'\n', nullif(case when c."Kind"='Poll' then 'Poll: ' else '' end||c."Body",''), f.names) full_body from "ChatMessages" c
 left join lateral (select count(*) files, string_agg(case when a."IsVoice" and coalesce(a."Transcript",'')<>'' then '[Voice note in the earlier app: '||a."Transcript"||']' else '[File in the earlier app: '||a."FileName"||']' end, E'\n' order by a."CreatedAt") names from "ChatAttachments" a where a."MessageId"=c."Id") f on true) x
SQL
NOTE="case when coalesce(\"Note\",'')='' and coalesce(\"MeetingTitle\",'')<>'' then 'Meeting: '||\"MeetingTitle\" else \"Note\" end"
load o_time "ws uuid, id uuid, uid uuid, day date, minutes int, task uuid, project uuid, created timestamptz, note_h text, note_n int, note2_h text" <<SQL
select "TenantId","Id","UserId","WorkDate","Minutes",coalesce("TaskId","WorkTaskId"),coalesce("ProjectId",(select w."ScopeProjectId" from "WorkItems" w where w."Id"=coalesce("TaskId","WorkTaskId"))),"CreatedAt",$(h "$NOTE"),length($(n "$NOTE")),$(h "$(m "$NOTE")") from "TimeEntries"
SQL
load o_leave "ws uuid, uid uuid, day date, request uuid, deleted bool, note bool, bytes int" <<<"select \"TenantId\",\"UserId\",\"WorkDate\",\"RequestId\",\"IsDeleted\",$(n '"Note"')<>'', $(bytes "$(m '"Note"')") from \"PlannedLeaves\""
load o_hol "ws uuid, day date, name_h text" <<<"select \"TenantId\",\"Date\",$(h '"Name"') from \"Holidays\""
load o_teams "ws uuid, id uuid, name_h text" <<<"select \"TenantId\",\"Id\",$(h '"Name"') from \"Teams\""
load o_teamp "ws uuid, team uuid, uid uuid" <<<'select "TenantId","TeamId","UserId" from "TeamMembers"'

# The new app is read through these views; the only things written are temporary tables, which vanish when the connection closes.
{
cat "$W/create.sql"
cat <<'SQL'
create temp table sel (ws uuid, type text, at timestamptz);
create temp table diff (ws uuid, verdict text, label text, msg text, item text, delta bigint default 0);
create temp table counts (ws uuid, ord int, label text, o bigint, n bigint);
create temp table totals (ws uuid, what text, label text, o bigint, n bigint);
create temp table named (ws uuid, eh text, uid uuid);
create temp table msg_state (ws uuid, id uuid, state text);
create temp table o_days (ws uuid, eh text, day date, uid uuid);
create temp table n_days (ws uuid, eh text, day date, late bool);
create temp view imp as select "WorkspaceId" ws, min("CreatedAt") at from "AuditLogs" where "Action"='workspace.imported' group by 1;
create temp view n_people as select m."WorkspaceId" ws, m."Id" mid, md5(lower(btrim(u."Email"))) eh, m."Role" as role, m."Status" status, m."ReportsToMemberId" boss, m."CreatedAt">i.at late
  from "Members" m join "Users" u on u."Id"=m."UserId" join imp i on i.ws=m."WorkspaceId";
create temp view n_tasks as select t.*, t."WorkspaceId" ws, a.eh assignee_eh, r.eh reporter_eh, t."CreatedAt">i.at late, t."UpdatedAt">i.at edited
  from "Tasks" t join imp i on i.ws=t."WorkspaceId" left join n_people a on a.mid=t."AssigneeMemberId" left join n_people r on r.mid=t."CreatedByMemberId";
SQL
cat <<SQL
create temp view ws_names as select "Id" id, $(h '"Name"') name_h from "Workspaces";
create temp view team_names as select "WorkspaceId" ws, "Id" id, $(h '"Name"') name_h from "Teams";
create temp view n_titles as select "Id" id, $(h '"Title"') title_h from "Tasks";
create temp view n_text as select id, md5(left(x, n2))=d2 same, md5(substr(split_part(x,'Firstversion:',2),1,first_n))=first_h first_same, split_part(x,'Resolution:',2) res, split_part(x,'Latestnote:',2) note, split_part(x,'Partof:',2) part from (select o.id, o.n2, o.d2, o.first_h, o.first_n, $(n 't."Description"') x from o_tasks o join "Tasks" t on t."Id"=o.id) y;
create temp view n_projects as select p.*, p."WorkspaceId" ws, p."CreatedAt">i.at late, $(h 'p."Name"') name_h, $(n 'p."Goal"') goal, l.eh lead_eh from "Projects" p join imp i on i.ws=p."WorkspaceId" left join n_people l on l.mid=p."LeadMemberId";
create temp view n_notes as select t."Id" id, t."ProjectId" project, $(n 't."Description"') txt from "Tasks" t where t."Title"='Project notes' and not exists (select 1 from o_tasks o where o.id=t."Id");
create temp view n_check as select c."WorkspaceId" ws, c."TaskId" task, c."Done" done, $(h 'c."Text"') text_h from "ChecklistItems" c;
create temp view n_hol as select "WorkspaceId" ws, "Date" as day, $(h '"Name"') name_h from "Holidays";
create temp view n_time as select t.*, t."WorkspaceId" ws, p.eh, t."CreatedAt">i.at late, $(h 't."Note"') note_h from "TimeEntries" t join imp i on i.ws=t."WorkspaceId" left join n_people p on p.mid=t."MemberId";
begin isolation level repeatable read read only;
SQL
cat "$W/data.sql"
cat <<'SQL'
-- ---------- Workspaces: which came, which stayed behind ----------
insert into sel select w.id, w.type, i.at from o_ws w join imp i on i.ws=w.id;
insert into diff
select null, case when w.deleted then 'expected' when x.live=0 or not x.anyone then 'expected' else 'PROBLEM' end, 'workspaces',
  case when w.deleted then 'workspace deleted in the earlier site, not brought over' when x.live=0 then 'empty workspace, not brought over' when not x.anyone then 'nobody there could still sign in, not brought over'
       when x.tasks+x.projects>0 then 'workspace with live work was NOT brought over' else 'workspace without projects or tasks was not brought over, but it holds messages, hours, leave or holidays' end,
  left(w.id::text,8)||case when w.deleted or x.live=0 then '' else format(' (%s: projects %s, tasks %s, messages %s, time entries %s, leave days %s, holidays %s)', lower(w.type), x.projects, x.tasks, x.msgs, x.hours, x.days, x.hol) end
from o_ws w cross join lateral (select *, projects+tasks+msgs+hours+days+hol live, exists (select 1 from o_people p join o_users u on u.uid=p.uid where p.ws=w.id and p.status='Active' and p.role<>'Guest' and u.on_) anyone from (select
  (select count(*) from o_projects p where p.ws=w.id and not p.deleted) projects, (select count(*) from o_tasks t where t.ws=w.id and not t.deleted) tasks,
  (select count(*) from o_msgs m where m.ws=w.id and not m.deleted and m.kind='User') msgs, (select count(*) from o_time h where h.ws=w.id and h.minutes>0) hours,
  (select count(*) from o_leave l where l.ws=w.id and not l.deleted) days, (select count(*) from o_hol h where h.ws=w.id) hol) y) x
where not exists (select 1 from imp i where i.ws=w.id);
insert into diff select w.id, 'PROBLEM', 'workspaces', 'the workspace name is different', left(w.id::text,8) from o_ws w join sel using (type) where sel.ws=w.id and w.type='Organization'
  and not exists (select 1 from ws_names x where x.id=w.id and x.name_h=w.name_h);
insert into diff select s.ws, 'PROBLEM', 'workspaces', 'nobody in the new workspace is an owner who can sign in', left(s.ws::text,8) from sel s where not exists (select 1 from n_people p where p.ws=s.ws and p.role=3 and p.status<>2);

insert into diff select w.id, case when (n."SuspendedAt" is not null)=(w.status='Suspended') then 'expected' else 'PROBLEM' end, 'workspaces', case when (n."SuspendedAt" is not null)=(w.status='Suspended') then 'was suspended there, so is paused here' else 'suspended in one of the two only' end, left(w.id::text,8) from o_ws w join sel s on s.ws=w.id join "Workspaces" n on n."Id"=w.id where w.status='Suspended' or n."SuspendedAt" is not null;

-- ---------- People ----------
insert into counts select s.ws, 1, 'people', (select count(*) from o_people p where p.ws=s.ws), (select count(*) from n_people p where p.ws=s.ws) from sel s;
insert into diff select p.ws, 'PROBLEM', 'people', 'person missing in the new app', left(p.uid::text,8), -1 from o_people p join sel s on s.ws=p.ws join o_users u on u.uid=p.uid where not exists (select 1 from n_people n where n.ws=p.ws and n.eh=u.eh);
insert into named select distinct x.ws, u.eh, u.uid from (select ws, lead uid from o_projects where not deleted union select t.ws, t.uid from o_team t join o_projects p on p.id=t.project and not p.deleted union select ws, assignee from o_tasks where not deleted union select ws, reporter from o_tasks where not deleted
  union select ws, who from o_stages union select ws, uid from o_comments union select ws, uid from o_convp union select ws, uid from o_msgs union select ws, uid from o_time union select ws, uid from o_leave) x join o_users u on u.uid=x.uid;
insert into diff select n.ws, case when n.late or (r.uid is not null and n.status=2) then 'expected' else 'PROBLEM' end, 'people',
  case when n.late then 'joined after the import' when r.uid is null then 'person in the new app who has nothing to do with the earlier workspace' when n.status=2 then 'had left the earlier workspace but is named on work: kept as removed'
       else 'had left the earlier workspace, but can get in to the new one' end, left(coalesce(r.uid,n.mid)::text,8), 1
  from n_people n join sel s on s.ws=n.ws left join named r on r.ws=n.ws and r.eh=n.eh where not exists (select 1 from o_people p join o_users u on u.uid=p.uid where p.ws=n.ws and u.eh=n.eh);
insert into diff select p.ws, case when may.be=(n.status<>2) then 'expected' else 'PROBLEM' end, 'people',
  case when may.be and n.status=2 then 'active person is removed in the new app' when n.status<>2 then may.why||', but can get in here' when p.role='Guest' then may.why||' (saw only some projects; everyone here sees all): removed here until invited again' else may.why||', so is removed here' end, left(p.uid::text,8)
  from o_people p join sel s on s.ws=p.ws join o_users u on u.uid=p.uid join n_people n on n.ws=p.ws and n.eh=u.eh
  cross join lateral (select p.status='Active' and u.on_ and p.role<>'Guest' be, case when p.role='Guest' then 'was a guest there' when p.status<>'Active' then 'was suspended there' else 'account was switched off there' end why) may where not may.be or n.status=2;
insert into diff select x.ws, case when x.n_role=3 and not x.has_owner then 'expected' else 'PROBLEM' end, 'people', case when x.n_role=3 and not x.has_owner then 'made owner, because the earlier workspace had none' else 'role is different' end, left(x.uid::text,8)
  from (select p.ws, p.uid, n.role n_role, case p.role when 'Owner' then 3 when 'Admin' then 2 when 'Manager' then 1 else 0 end want, exists (select 1 from o_people q where q.ws=p.ws and q.role='Owner') has_owner
        from o_people p join sel s on s.ws=p.ws join o_users u on u.uid=p.uid join n_people n on n.ws=p.ws and n.eh=u.eh) x where n_role<>want;
-- Whoever cannot sign in here is stepped over, up to the first person who can.
insert into diff
with recursive up as (select ws, uid start, boss at, 1 d from o_people where boss is not null and boss<>uid union all select u.ws, u.start, p.boss, d+1 from up u join o_people p on p.ws=u.ws and p.uid=u.at where p.boss is not null and u.at<>u.start and d<100),
want as (select distinct on (up.ws, up.start) up.ws, up.start, n.eh, up.d from up join o_users u on u.uid=up.at join n_people n on n.ws=up.ws and n.eh=u.eh and n.status<>2 where up.at<>up.start order by up.ws, up.start, up.d)
select p.ws, v.verdict, 'people', case when v.verdict='PROBLEM' then 'reports to somebody else' when nb.eh is null and w.eh is not null then 'reporting line went round in a circle and was cut' else 'manager cannot sign in any more: reports to the next one up' end, left(p.uid::text,8)
  from o_people p join sel s on s.ws=p.ws join o_users u on u.uid=p.uid join n_people n on n.ws=p.ws and n.eh=u.eh left join o_users b on b.uid=p.boss and p.boss<>p.uid
  left join want w on w.ws=p.ws and w.start=p.uid left join n_people nb on nb.mid=n.boss
  cross join lateral (select case when nb.eh is not distinct from w.eh or (nb.eh is null and exists (select 1 from up where up.ws=p.ws and up.at=up.start and (up.start=p.uid))) then 'expected' else 'PROBLEM' end verdict) v
  where nb.eh is distinct from b.eh or v.verdict='PROBLEM';

-- ---------- Teams ----------
insert into counts select s.ws, 11, 'teams', (select count(*) from o_teams t where t.ws=s.ws), (select count(*) from "Teams" t where t."WorkspaceId"=s.ws) from sel s;
insert into diff select t.ws, 'PROBLEM', 'teams', 'team is missing or has another name', left(t.id::text,8) from o_teams t join sel s on s.ws=t.ws where not exists (select 1 from team_names n where n.ws=t.ws and n.id=t.id and n.name_h=t.name_h);
insert into diff select x.ws, case when x.gone or x.same and x.c>1 then 'expected' else 'PROBLEM' end, 'teams', case when x.gone then 'cannot sign in any more, so is in no team' when x.same then 'was in more than one team; one is kept' else 'person is in none of their teams' end, left(x.uid::text,8)
  from (select m.ws, m.uid, count(*) c, bool_or(n.team=m.team) is true same, bool_and(n.status=2) gone from o_teamp m join sel s on s.ws=m.ws join o_users u on u.uid=m.uid join (select a.ws, a.eh, a.status, b."TeamId" team from n_people a join "Members" b on b."Id"=a.mid) n on n.ws=m.ws and n.eh=u.eh
    where exists (select 1 from o_people p where p.ws=m.ws and p.uid=m.uid) group by m.ws, m.uid) x where x.gone or not x.same or x.c>1;

-- ---------- Projects ----------
insert into counts select s.ws, 2, 'projects', (select count(*) from o_projects p where p.ws=s.ws and not deleted), (select count(*) from n_projects p where p.ws=s.ws) from sel s;
insert into diff select p.ws, case when p.deleted then 'expected' else 'PROBLEM' end, 'projects', case when p.deleted then 'deleted there, not brought over' else 'project missing in the new app' end, left(p.id::text,8), case when p.deleted then 0 else -1 end
  from o_projects p join sel s on s.ws=p.ws where not exists (select 1 from n_projects n where n."Id"=p.id and n.ws=p.ws);
insert into diff select p.ws, 'PROBLEM', 'projects', 'project deleted there is in the new app', left(p.id::text,8), 1 from o_projects p join sel s on s.ws=p.ws join n_projects n on n."Id"=p.id and n.ws=p.ws where p.deleted;
insert into diff select n.ws, case when n.late or v.gen then 'expected' else 'PROBLEM' end, 'projects', case when n.late then 'made in the new app after the import' when v.gen then 'new project that holds the work without a project' else 'project that is not in the earlier site' end, left(n."Id"::text,8), 1
  from n_projects n join sel s on s.ws=n.ws cross join lateral (select n."Name"='General work' and exists (select 1 from "Tasks" t where t."ProjectId"=n."Id") and not exists (select 1 from "Tasks" t join o_tasks o on o.id=t."Id" where t."ProjectId"=n."Id" and o.project is not null and not o.project_gone) gen) v
  where not exists (select 1 from o_projects p where p.id=n."Id");
insert into diff select p.ws, x.verdict, 'projects', x.msg, left(p.id::text,8) from o_projects p join sel s on s.ws=p.ws join n_projects n on n."Id"=p.id and n.ws=p.ws left join o_users l on l.uid=p.lead left join lateral (select bool_or(md5(left(x.txt,p.n2))=p.d2) whole, bool_or(strpos(x.txt,'Startdatethere:'||p.st)>0) start_kept from n_notes x where x.project=p.id) w on true left join n_people op on op.ws=p.ws and op.eh=l.eh left join n_people np on np.mid=n."LeadMemberId" cross join lateral (values
  ('PROBLEM','name is different', p.name_h<>n.name_h), ('PROBLEM','start or end date is different', p.due is distinct from n."EndDate" or (p.st is distinct from n."StartDate" and not (p.st>p.due and n."StartDate" is null and w.start_kept is true))),
  ('expected','started after it ended; the start date is only in "Project notes"', p.st>p.due and n."StartDate" is null and w.start_kept),
  ('PROBLEM','hours budget is different', coalesce(p.budget,0)<>coalesce(n."HoursBudget",0)), ('PROBLEM','lead is different', l.eh is distinct from n.lead_eh and not (op.status=2 and np.role=3 and np.status<>2)), ('expected','the lead can no longer sign in, so the owner leads it', l.eh is distinct from n.lead_eh and op.status=2 and np.role=3 and np.status<>2),
  ('PROBLEM','archived there, open here (or the other way round)', p.archived<>(n."ArchivedAt" is not null)),
  ('PROBLEM','description is cut short or changed', p.n2>0 and md5(left(n.goal,p.n2))<>p.d2 and w.whole is not true),
  ('expected','description is longer than a goal can be: the start is the goal, the whole text is in the task "Project notes"', p.n2>0 and md5(left(n.goal,p.n2))<>p.d2 and w.whole),
  ('expected','short code changed (at least 2 letters and digits, starting with a letter), so task codes look different', p.key<>n."Key"),
  ('expected','was '||case p.status when 'OnHold' then 'on hold' when 'Completed' then 'completed' else 'cancelled' end||'; the new app only knows open and archived', p.status in ('OnHold','Completed','Cancelled'))) x(verdict,msg,bad) where x.bad and not p.deleted;
insert into diff select t.ws, case when gone.mid is null then 'PROBLEM' else 'expected' end, 'projects', case when gone.mid is null then 'person is no longer in the project team' else 'cannot sign in any more, so is not in the project team' end, left(t.project::text,8)||'/'||left(t.uid::text,8) from o_team t join sel s on s.ws=t.ws join o_projects p on p.id=t.project and not p.deleted join o_users u on u.uid=t.uid left join n_people gone on gone.ws=t.ws and gone.eh=u.eh and gone.status=2
  where exists (select 1 from n_projects n where n."Id"=t.project) and not exists (select 1 from "ProjectMembers" m join n_people n on n.mid=m."MemberId" where m."ProjectId"=t.project and n.eh=u.eh);

-- ---------- Tasks ----------
insert into counts select s.ws, 3, 'tasks', (select count(*) from o_tasks t where t.ws=s.ws and not deleted), (select count(*) from n_tasks t where t.ws=s.ws) from sel s;
insert into diff select t.ws, v.verdict, 'tasks', v.msg, left(t.id::text,8), case when t.deleted then 0 else -1 end from o_tasks t join sel s on s.ws=t.ws cross join lateral (select
    case when t.deleted or (t.project_gone and t.kind<>'Operational') then 'expected' else 'PROBLEM' end verdict,
    case when t.deleted then 'deleted there, not brought over' when t.project_gone and t.kind<>'Operational' then 'belonged to a deleted project, not brought over'
         when t.project_gone then 'live ticket is missing: only the project it pointed to was deleted' else 'task missing in the new app' end msg) v
  where not exists (select 1 from n_tasks n where n."Id"=t.id and n.ws=t.ws);
insert into diff select t.ws, 'PROBLEM', 'tasks', 'task deleted there is in the new app', left(t.id::text,8), 1 from o_tasks t join sel s on s.ws=t.ws join n_tasks n on n."Id"=t.id and n.ws=t.ws where t.deleted;
insert into diff select n.ws, case when n.late or v.plan or v.notes then 'expected' else 'PROBLEM' end, 'tasks', case when n.late then 'made in the new app after the import' when v.plan then 'stage plan of a project, now one task with a checklist' when v.notes then 'long description of a project, now a task "Project notes"' else 'task that is not in the earlier site' end, left(n."Id"::text,8), 1
  from n_tasks n join sel s on s.ws=n.ws cross join lateral (select n."Title"='Project stages' and (select count(*) from o_stages g where g.project=n."ProjectId")=(select count(*) from n_check c where c.task=n."Id") and exists (select 1 from o_stages g where g.project=n."ProjectId")
    and not exists (select 1 from n_tasks z where z."ProjectId"=n."ProjectId" and z."Title"=n."Title" and z."Id"<n."Id") plan, exists (select 1 from n_notes x join o_projects p on p.id=x.project where x.id=n."Id" and ((p.n2>0 and md5(left(x.txt,p.n2))=p.d2) or p.st>p.due)) and (select count(*) from n_notes x where x.project=n."ProjectId")=1 notes) v
  where not exists (select 1 from o_tasks t where t.id=n."Id");
insert into diff select g.ws, 'PROBLEM', 'tasks', 'stage plan of a project is missing', left(g.project::text,8) from o_stages g join sel s on s.ws=g.ws join o_projects p on p.id=g.project and not p.deleted
  where (g.planned or g.status<>'Pending') and not exists (select 1 from n_tasks n where n."ProjectId"=g.project and n."Title"='Project stages') group by g.ws, g.project;
insert into diff select g.ws, 'expected', 'tasks', 'project had only an untouched stage list (no dates, nothing started): left out', left(g.project::text,8) from o_stages g join sel s on s.ws=g.ws join o_projects p on p.id=g.project and not p.deleted
  group by g.ws, g.project having not bool_or(g.planned or g.status<>'Pending');
-- One line for every field that is not the same. A task changed in the new app since then may differ.
insert into diff select o.ws, case when n.edited and x.verdict='PROBLEM' then 'expected' else x.verdict end, 'tasks', case when n.edited and x.verdict='PROBLEM' then 'changed in the new app after the import: ' else '' end||x.msg, left(o.id::text,8)
  from o_tasks o join sel s on s.ws=o.ws join n_tasks n on n."Id"=o.id and n.ws=o.ws join n_titles tt on tt.id=o.id join n_text d on d.id=o.id left join o_users a on a.uid=o.assignee left join o_users r on r.uid=o.reporter cross join lateral (values
  ('PROBLEM','title is different', tt.title_h<>o.title_h), ('PROBLEM','start date is different', o.st is distinct from n."StartDate" and not (o.st>o.due and n."StartDate" is null and strpos(n."Description",'Start date there: '||o.st)>0)), ('expected','started after it was due; the start date is only in the description', o.st>o.due and n."StartDate" is null and strpos(n."Description",'Start date there: '||o.st)>0), ('PROBLEM','due date is different', o.due is distinct from n."DueDate"),
  ('PROBLEM','status is different', o.want<>n."Status"), ('PROBLEM','priority is different', o.prio<>n."Priority"), ('PROBLEM','assignee is different', a.eh is distinct from n.assignee_eh), ('PROBLEM','reporter is different', r.eh is distinct from n.reporter_eh),
  ('PROBLEM','estimate is different', coalesce(o.est,0)<>coalesce(n."EstimateHours",0)), ('PROBLEM','created date is different', o.created<>n."CreatedAt"), ('PROBLEM','completed date is different', o.want=3 and o.done_at is not null and o.done_at is distinct from n."CompletedAt"),
  ('PROBLEM','is in another project', o.project is not null and not o.project_gone and o.project<>n."ProjectId"), ('PROBLEM','description is cut short or changed', o.n2>0 and not d.same),
  ('PROBLEM','stage, latest note or resolution is missing from the description', (o.stage and strpos(n."Description",'Stage: ')=0) or (o.note and strpos(n."Description",'Latest note: ')=0) or (o.res and strpos(n."Description",'Resolution: ')=0)),
  ('PROBLEM','latest note or resolution is cut short or changed', (o.res and md5(left(d.res,o.res_l))<>o.res_h) or (o.note and md5(left(d.note,o.note_l))<>o.note_h)),
  ('PROBLEM','task number is different', o.type='Task' and o.num<>n."Number"), ('expected','issue, action item or ticket: got a new number', o.type<>'Task' and o.num<>n."Number"),
  ('expected','was on hold; the new app has no such status, shown as to do', o.was='OnHold'), ('expected','was cancelled; now done, with "Cancelled:" in front of the title', o.was='Cancelled'),
  ('expected','was critical; high is the highest here', o.prio_was='Critical'), ('PROBLEM','sub-task that is not linked to its parent and does not name it', o.sub_h is not null and n."ParentTaskId" is null and not exists (select 1 from generate_series(1,length(d.part)) k where substr(d.part,k,1)='-' and md5(left(substr(d.part,k+1),o.sub_n))=o.sub_h)),
  ('expected','was a sub-task; now an ordinary task that names its parent', o.sub_h is not null),
  ('PROBLEM','time of day on the due date is lost', o.due_time is not null and strpos(n."Description",'Due at '||o.due_time)=0), ('expected','had a time of day on the due date; it is in the description now', o.due_time is not null),
  ('PROBLEM','first version of the issue text is lost', o.first_h is not null and d.first_same is not true), ('expected','issue text was rewritten later; both versions are in the description', o.first_h is not null)) x(verdict,msg,bad) where x.bad and not o.deleted;
insert into totals select ws, 'tasks by status', st, sum(o), sum(n) from (
  select o.ws, o.want st, 1 o, 0 n from o_tasks o join sel s on s.ws=o.ws left join n_tasks n on n."Id"=o.id where not o.deleted and not (o.project_gone and n."Id" is null) and n.edited is not true
  union all select n.ws, n."Status", 0, 1 from n_tasks n join sel s on s.ws=n.ws join o_tasks o on o.id=n."Id" where not n.edited) x group by 1,3;
insert into totals select ws, 'tasks by person', who, sum(o), sum(n) from (
  select o.ws, coalesce(u.eh,'nobody') who, 1 o, 0 n from o_tasks o join sel s on s.ws=o.ws left join n_tasks n on n."Id"=o.id left join o_users u on u.uid=o.assignee where not o.deleted and not (o.project_gone and n."Id" is null) and n.edited is not true
  union all select n.ws, coalesce(n.assignee_eh,'nobody'), 0, 1 from n_tasks n join sel s on s.ws=n.ws join o_tasks o on o.id=n."Id" where not n.edited) x group by 1,3;

-- ---------- Checklists and what a task waits for ----------
insert into counts select s.ws, 4, 'checklist items', (select count(*) from o_check c where c.ws=s.ws), (select count(*) from n_check c where c.ws=s.ws) from sel s;
insert into diff select c.ws, case when t.deleted or t.project_gone then 'expected' else 'PROBLEM' end, 'checklist items', case when t.deleted or t.project_gone then 'of a task that was deleted there' else 'of a task that is missing' end, left(c.task::text,8), -1
  from o_check c join sel s on s.ws=c.ws left join o_tasks t on t.id=c.task where not exists (select 1 from n_tasks n where n."Id"=c.task);
insert into diff select c.ws, 'expected', 'checklist items', 'steps of a stage plan, or added to a new task', left(c.task::text,8), 1 from n_check c join sel s on s.ws=c.ws where not exists (select 1 from o_tasks t where t.id=c.task);
insert into diff select coalesce(a.ws,b.ws), case when n.edited then 'expected' else 'PROBLEM' end, 'checklist items', case when n.edited then 'task changed in the new app after the import: ' else '' end||case when b.task is null then 'item is missing, or its text or tick is different' else 'item that was not there, or with another text or tick' end, left(n."Id"::text,8), case when b.task is null then -1 else 1 end
  from (select *, row_number() over (partition by task,text_h,done) k from o_check where ws in (select ws from sel) and exists (select 1 from n_tasks n where n."Id"=task)) a
  full join (select c.*, row_number() over (partition by task,text_h,done) k from n_check c where ws in (select ws from sel) and exists (select 1 from o_tasks t where t.id=task)) b on (a.task,a.text_h,a.done,a.k)=(b.task,b.text_h,b.done,b.k)
  join n_tasks n on n."Id"=coalesce(a.task,b.task) where a.task is null or b.task is null;
insert into diff select d.ws, 'PROBLEM', 'dependencies', '"waits for" link between two tasks is missing', left(d.task::text,8) from o_deps d join sel s on s.ws=d.ws where d.task<>d.dep and exists (select 1 from n_tasks n where n."Id"=d.task) and exists (select 1 from n_tasks n where n."Id"=d.dep)
  and not exists (select 1 from "TaskDependencies" n where n."TaskId"=d.task and n."DependsOnTaskId"=d.dep);
insert into diff select d.ws, 'expected', 'dependencies', 'special kind of "waits for" link; now an ordinary one', left(d.task::text,8) from o_deps d join sel s on s.ws=d.ws join n_tasks n on n."Id"=d.task where d.type<>'FinishToStart';

-- ---------- Comments (encrypted: compared by task, writer, time and length) ----------
insert into counts select s.ws, 5, 'comments', (select count(*) from o_comments c where c.ws=s.ws and not deleted), (select count(*) from "Comments" c where c."WorkspaceId"=s.ws) from sel s;
insert into diff select c.ws, case when c.empty or t.deleted or (t.project_gone and t.kind<>'Operational') then 'expected' else 'PROBLEM' end, 'comments', case when c.empty then 'without any text' when t.deleted or (t.project_gone and t.kind<>'Operational') then 'on a task that was deleted there' else 'on a task that is missing' end, left(c.id::text,8), -1
  from o_comments c join sel s on s.ws=c.ws left join o_tasks t on t.id=c.task where not c.deleted and (c.empty or not exists (select 1 from n_tasks n where n."Id"=c.task));
insert into diff select c.ws, 'expected', 'comments', 'deleted there, not brought over', left(c.id::text,8) from o_comments c join sel s on s.ws=c.ws where c.deleted;
insert into diff select coalesce(a.ws,b.ws), case when a.id is null and b.late then 'expected' else 'PROBLEM' end, 'comments',
  case when a.id is null and b.late then 'written in the new app after the import' when a.id is null then 'comment that is not in the earlier site' when b.id is null then 'comment missing (or another writer or time)' else 'comment is there but its length is different: text lost or changed' end,
  left(coalesce(a.id,b.id)::text,8), case when a.id is null then 1 when b.id is null then -1 else 0 end
  from (select c.*, u.eh, row_number() over (partition by c.task,u.eh,c.created order by c.b1) k from o_comments c join sel s on s.ws=c.ws join o_users u on u.uid=c.uid where not c.deleted and not c.empty and exists (select 1 from n_tasks n where n."Id"=c.task)) a
  full join (select c."WorkspaceId" ws, c."Id" id, c."TaskId" task, p.eh, c."CreatedAt" created, c."CreatedAt">s.at late, octet_length(c."BodyCipher")-45 len, row_number() over (partition by c."TaskId",p.eh,c."CreatedAt" order by octet_length(c."BodyCipher")) k from "Comments" c join sel s on s.ws=c."WorkspaceId" left join n_people p on p.mid=c."AuthorMemberId") b
  on (a.task,a.eh,a.created,a.k)=(b.task,b.eh,b.created,b.k) where a.id is null or b.id is null or b.len<>a.b2 or b.len<=0;

-- ---------- Chat ----------
insert into counts select s.ws, 6, 'conversations', (select count(*) from o_conv c where c.ws=s.ws), (select count(*) from "Conversations" c where c."WorkspaceId"=s.ws) from sel s;
insert into diff select c.ws, case when x.gone or x.live=0 then 'expected' else 'PROBLEM' end, 'conversations', case when x.gone then 'chat of a deleted project, not brought over' when x.live=0 then 'chat without a message that can be read, not brought over' else 'chat with messages is missing in the new app' end, left(c.id::text,8), -1
  from o_conv c join sel s on s.ws=c.ws cross join lateral (select c.type='Project' and not exists (select 1 from o_projects p where p.id=c.project and not p.deleted) gone, (select count(*) from o_msgs m where m.conv=c.id and m.kind in ('User','Poll') and not m.deleted and not m.sealed) live) x
  where not exists (select 1 from "Conversations" n where n."Id"=c.id and n."WorkspaceId"=c.ws);
insert into diff select n."WorkspaceId", case when n."CreatedAt">s.at or v.auto then 'expected' else 'PROBLEM' end, 'conversations', case when n."CreatedAt">s.at then 'made in the new app after the import' when v.auto then 'new empty chat for a project that had none' else 'chat that is not in the earlier site' end, left(n."Id"::text,8), 1
  from "Conversations" n join sel s on s.ws=n."WorkspaceId" cross join lateral (select n."ProjectId" is not null and not exists (select 1 from o_conv c where c.project=n."ProjectId") auto) v where not exists (select 1 from o_conv c where c.id=n."Id");
insert into diff select c.ws, 'PROBLEM', 'conversations', case when (c.type='Direct')<>(n."Kind"=1) then 'chat is of another kind' else 'chat belongs to another project' end, left(c.id::text,8) from o_conv c join sel s on s.ws=c.ws join "Conversations" n on n."Id"=c.id where (c.type='Direct')<>(n."Kind"=1) or (c.type='Project' and c.project is distinct from n."ProjectId");
insert into diff select p.ws, case when g.mid is null then 'PROBLEM' else 'expected' end, 'conversations', case when g.mid is null then 'person is no longer in the chat' else 'cannot sign in any more, so is not in the chat' end, left(p.conv::text,8)||'/'||left(p.uid::text,8) from o_convp p join sel s on s.ws=p.ws join o_users u on u.uid=p.uid left join n_people g on g.ws=p.ws and g.eh=u.eh and g.status=2
  where exists (select 1 from "Conversations" n where n."Id"=p.conv) and not exists (select 1 from "ConversationMembers" m join n_people n on n.mid=m."MemberId" where m."ConversationId"=p.conv and n.eh=u.eh);
insert into diff select n."WorkspaceId", 'PROBLEM', 'conversations', 'somebody can read a private chat they were not in', left(n."Id"::text,8) from "Conversations" n join sel s on s.ws=n."WorkspaceId" join o_conv c on c.id=n."Id" and c.type<>'Project' join "ConversationMembers" m on m."ConversationId"=n."Id" join n_people p on p.mid=m."MemberId"
  where not p.late and p.status<>2 and not exists (select 1 from o_convp q join o_users u on u.uid=q.uid where q.conv=c.id and u.eh=p.eh);
insert into counts select s.ws, 7, 'chat messages', (select count(*) from o_msgs m where m.ws=s.ws and not deleted), (select count(*) from "Messages" m where m."WorkspaceId"=s.ws) from sel s;
insert into msg_state select m.ws, m.id, case when m.deleted then 'deleted there, not brought over' when m.kind='System' then 'line written by the earlier app itself ("... joined"), not brought over' when m.kind='Meeting' then 'meeting card, not brought over'
    when m.sealed then 'locked on the sender''s own device: nobody can move it' when m.empty then 'without any text' when n."Id" is null and c.type='Project' and not exists (select 1 from o_projects p where p.id=c.project and not p.deleted) then 'in the chat of a deleted project'
    when n."Id" is null then 'LOST in a chat that is missing' when m.uid is null then 'LOST because the writer is unknown' end
  from o_msgs m join sel s on s.ws=m.ws left join o_conv c on c.id=m.conv left join "Conversations" n on n."Id"=m.conv;
insert into diff select x.ws, case when x.state like 'LOST%' then 'PROBLEM' else 'expected' end, 'chat messages', x.state, left(x.id::text,8), case when x.state like 'deleted%' then 0 else -1 end from msg_state x where x.state is not null;
insert into diff select coalesce(a.ws,b.ws), case when a.id is null and b.late then 'expected' else 'PROBLEM' end, 'chat messages',
  case when a.id is null and b.late then 'written in the new app after the import' when a.id is null then 'message that is not in the earlier site' when b.id is null then 'message missing (or another writer or time)' else 'message is there but its length is different: text lost or changed' end,
  left(coalesce(a.id,b.id)::text,8), case when a.id is null then 1 when b.id is null then -1 else 0 end
  from (select m.*, u.eh, row_number() over (partition by m.conv,u.eh,m.created order by m.b1) k from o_msgs m join msg_state x on x.id=m.id and x.state is null join o_users u on u.uid=m.uid) a
  full join (select m."WorkspaceId" ws, m."Id" id, m."ConversationId" conv, p.eh, m."CreatedAt" created, m."CreatedAt">s.at late, octet_length(m."BodyCipher")-45 len, row_number() over (partition by m."ConversationId",p.eh,m."CreatedAt" order by octet_length(m."BodyCipher")) k from "Messages" m join sel s on s.ws=m."WorkspaceId" left join n_people p on p.mid=m."AuthorMemberId") b
  on (a.conv,a.eh,a.created,a.k)=(b.conv,b.eh,b.created,b.k) where a.id is null or b.id is null or b.len<>a.b2 or (b.len<=0 and not b.late);
insert into diff select m.ws, 'expected', 'chat messages', x.msg, left(m.id::text,8) from o_msgs m join msg_state z on z.id=m.id and z.state is null cross join lateral (values ('had a file: only its name came over, the file did not', m.files>0), ('was a poll: the question came over, the votes did not', m.kind='Poll')) x(msg,bad) where x.bad;
-- Answers: threads are one level deep in the new app, so an answer belongs to the topmost message that also came over.
insert into diff
with recursive up as (select m.id start, m.above at, 1 d from o_msgs m join msg_state z on z.id=m.above and z.state is null where m.above is not null
  union all select u.start, m.above, d+1 from up u join o_msgs m on m.id=u.at join msg_state z on z.id=m.above and z.state is null where d<1000),
top as (select distinct on (start) start, at from up order by start, d desc)
select m.ws, case when x.same then 'expected' else 'PROBLEM' end, 'chat messages', case when not x.same then 'answer is not under the message it answered' when m.above is null then '' when t.at is null then 'answered a message that did not come over: now an ordinary message' else 'was an answer; now in the thread of the first message' end, left(m.id::text,8)
  from o_msgs m join msg_state z on z.id=m.id and z.state is null join sel s on s.ws=m.ws left join top t on t.start=m.id left join "Messages" n on n."Id"=m.id cross join lateral (select n."Id" is not null and n."ParentMessageId" is not distinct from t.at same) x where m.above is not null or not x.same;

-- ---------- Hours ----------
insert into counts select s.ws, 8, 'minutes of work', (select coalesce(sum(minutes),0) from o_time t where t.ws=s.ws), (select coalesce(sum("Minutes"),0) from "TimeEntries" t where t."WorkspaceId"=s.ws) from sel s;
insert into diff select t.ws, case when t.minutes<=0 then 'expected' else 'PROBLEM' end, 'minutes of work', case when t.minutes<=0 then 'entry with no minutes (a timer that was still running), not brought over' else 'entry longer than a day was cut to 24 hours' end, left(t.id::text,8), case when t.minutes<=0 then -t.minutes else 1440-t.minutes end
  from o_time t join sel s on s.ws=t.ws where t.minutes<=0 or (t.minutes>1440 and exists (select 1 from n_time n join o_users u on u.uid=t.uid and u.eh=n.eh where n.ws=t.ws and n."CreatedAt"=t.created and n."Minutes"=1440));
insert into diff select coalesce(a.ws,b.ws), case when a.id is null and b.late then 'expected' else 'PROBLEM' end, 'minutes of work',
  case when a.id is null and b.late then 'time written down in the new app after the import' when a.id is null then 'time entry that is not in the earlier site' when b.id is null then 'time entry missing (or another person, day or number of minutes)' when b.task is distinct from a.want_task then 'time entry is on another task' when b.project is distinct from a.want_project then 'time entry is on another project' else 'note is cut short or changed' end,
  left(coalesce(a.id,b.id)::text,8), case when a.id is null then b.minutes when b.id is null then -a.mm else 0 end
  from (select t.*, u.eh, least(t.minutes, case when exists (select 1 from n_time n where n.ws=t.ws and n.eh=u.eh and n."CreatedAt"=t.created and n."Minutes"=t.minutes) then t.minutes else 1440 end) mm, k."Id" want_task, coalesce(k."ProjectId",p."Id") want_project,
      row_number() over (partition by t.ws,u.eh,t.day,t.minutes,t.created order by t.task,t.note_h) k from o_time t join sel s on s.ws=t.ws join o_users u on u.uid=t.uid left join n_tasks k on k."Id"=t.task and exists (select 1 from o_tasks z where z.id=t.task) left join n_projects p on p."Id"=t.project where t.minutes>0) a
  full join (select n.ws, n."Id" id, n.eh, n."Date" as day, n."Minutes" minutes, n."CreatedAt" created, n."TaskId" task, n."ProjectId" project, n.note_h, n.late, row_number() over (partition by n.ws,n.eh,n."Date",n."Minutes",n."CreatedAt" order by n."TaskId",n.note_h) k from n_time n join sel s on s.ws=n.ws) b
  on (a.ws,a.eh,a.day,a.mm,a.created,a.k)=(b.ws,b.eh,b.day,b.minutes,b.created,b.k)
  where a.id is null or b.id is null or b.task is distinct from a.want_task or b.project is distinct from a.want_project or b.note_h<>a.note2_h;
insert into totals select ws, 'minutes by person', eh, sum(o), sum(n) from (select t.ws, u.eh, t.minutes o, 0 n from o_time t join sel s on s.ws=t.ws join o_users u on u.uid=t.uid union all select n.ws, n.eh, 0, n."Minutes" from n_time n join sel s on s.ws=n.ws where not n.late) x group by 1,3;

-- ---------- Leave and holidays ----------
insert into o_days select distinct l.ws, u.eh, l.day, u.uid from o_leave l join sel s on s.ws=l.ws join o_users u on u.uid=l.uid where not l.deleted;
insert into n_days select distinct p.ws, p.eh, d::date, bool_and(l."CreatedAt">s.at) from "LeaveRequests" l join sel s on s.ws=l."WorkspaceId" left join n_people p on p.mid=l."MemberId" cross join lateral generate_series(l."StartDate"::timestamp, l."EndDate"::timestamp, '1 day') d where l."Status" in (0,1) group by 1,2,3;
insert into counts select s.ws, 9, 'leave days', (select count(*) from o_days d where d.ws=s.ws), (select count(*) from n_days d where d.ws=s.ws) from sel s;
insert into diff select o.ws, 'PROBLEM', 'leave days', 'leave day missing', left(o.uid::text,8)||' '||o.day, -1 from o_days o where not exists (select 1 from n_days n where (n.ws,n.eh,n.day)=(o.ws,o.eh,o.day));
insert into diff select n.ws, case when n.late or x.off then 'expected' else 'PROBLEM' end, 'leave days', case when n.late then 'asked for in the new app after the import' when x.off then 'weekend or holiday between two leave days, now inside one leave' else 'working day is now leave, because days with a gap were joined' end, coalesce(left(u.uid::text,8),'?')||' '||n.day, 1
  from n_days n left join o_users u on u.eh=n.eh cross join lateral (select extract(isodow from n.day)>5 or exists (select 1 from o_hol h where h.ws=n.ws and h.day=n.day) off) x where not exists (select 1 from o_days o where (n.ws,n.eh,n.day)=(o.ws,o.eh,o.day));
insert into diff select l.ws, 'PROBLEM', 'leave days', 'note written with the leave is lost', left(l.request::text,8) from o_leave l join sel s on s.ws=l.ws join o_users u on u.uid=l.uid where l.note and not l.deleted
  and not exists (select 1 from "LeaveRequests" n join n_people p on p.mid=n."MemberId" where p.ws=l.ws and p.eh=u.eh and l.day between n."StartDate" and n."EndDate" and octet_length(n."ReasonCipher")-45=l.bytes) group by l.ws, l.request;
insert into diff select l.ws, 'expected', 'leave days', 'cancelled there, not brought over', left(l.uid::text,8)||' '||l.day from o_leave l join sel s on s.ws=l.ws where l.deleted;
insert into counts select s.ws, 10, 'holidays', (select count(*) from o_hol h where h.ws=s.ws), (select count(*) from n_hol h where h.ws=s.ws) from sel s;
insert into diff select x.ws, 'expected', 'holidays', 'same day and name for more than one region, kept once', x.day::text, 1-x.c from (select ws, day, name_h, count(*) c from o_hol group by 1,2,3) x join sel s on s.ws=x.ws where x.c>1;
insert into diff select o.ws, 'PROBLEM', 'holidays', 'holiday missing (or another name)', o.day::text, -1 from (select distinct ws, day, name_h from o_hol) o join sel s on s.ws=o.ws where not exists (select 1 from n_hol n where (n.ws,n.day,n.name_h)=(o.ws,o.day,o.name_h));
insert into diff select n.ws, 'PROBLEM', 'holidays', 'holiday that is not in the earlier site (fine if somebody added it since)', n.day::text, count(*)-(case when o.day is null then 0 else 1 end)
  from n_hol n join sel s on s.ws=n.ws left join (select distinct ws, day, name_h from o_hol) o on (n.ws,n.day,n.name_h)=(o.ws,o.day,o.name_h) group by n.ws, n.day, n.name_h, o.day having o.day is null or count(*)>1;

-- ---------- Every count must be explained by the lines above; totals must be equal ----------
insert into diff select c.ws, 'PROBLEM', c.label, format('%s there, %s here, and the reasons found explain only %s of the difference', c.o, c.n, coalesce(d.x,0)), '' from counts c left join (select ws, label, sum(delta) x from diff group by 1,2) d using (ws,label) where c.o+coalesce(d.x,0)<>c.n;
insert into diff select t.ws, 'PROBLEM', t.what, format('%s there, %s here', t.o, t.n), case when t.what='tasks by status' then (array['to do','in progress','in review','done'])[t.label::int+1] else coalesce((select left(uid::text,8) from o_users u where u.eh=t.label limit 1), t.label) end from totals t where t.o<>t.n;

\pset format unaligned
\pset tuples_only on
\pset fieldsep ''
select '== All workspaces' || E'\n' || format('  %s in the earlier site, %s brought over. Newest task, message or time entry in the earlier copy: %s UTC (anything written there later is not in either database)', (select count(*) from o_ws), (select count(*) from sel), to_char((select max(greatest(created)) from (select max(created) created from o_tasks union all select max(created) from o_msgs union all select max(created) from o_time) x) at time zone 'utc','YYYY-MM-DD HH24:MI'));
select line from (
  select null::uuid ws, 0 a, 0 b, '' c, null line where false
  union all select d.ws, 2, case d.verdict when 'PROBLEM' then 0 else 1 end, d.label||d.msg, format('  %s %s: %s [%s]%s', case d.verdict when 'PROBLEM' then 'PROBLEM  ' else 'expected:' end, d.label, d.msg, count(*), case when string_agg(d.item,'')='' then '' else ' '||array_to_string((array_agg(distinct d.item))[1:5], ', ')||case when count(distinct d.item)>5 then ', ...' else '' end end) from diff d group by d.ws, d.verdict, d.label, d.msg
  union all select s.ws, 0, 0, '', E'\n== Workspace '||left(s.ws::text,8)||' ('||lower(s.type)||'), brought over '||to_char(s.at at time zone 'utc','YYYY-MM-DD HH24:MI')||' UTC' from sel s
  union all select c.ws, 1, c.ord, '', format('  %-18s %8s there %8s here', c.label, c.o, c.n) from counts c
  union all select t.ws, 1, 20, t.what, format('  %-18s %s', t.what, case when t.what='tasks by status' then string_agg(format('%s %s=%s', case when t.label ~ '^[0-3]$' then (array['to do','in progress','in review','done'])[t.label::int+1] end, t.o, t.n), ', ' order by t.label) else format('%s compared, %s the same', count(*), count(*) filter (where t.o=t.n)) end) from totals t group by t.ws, t.what
) x order by ws nulls first, a, b, c;
rollback;
SQL
} > "$W/run.sql"
"${NEW[@]}" -XqAt -v ON_ERROR_STOP=1 < "$W/run.sql" | tee "$W/out"

# ---------- Old tables with rows that have no place in the new app ----------
# Compared above, or the settings behind it.
DONE="Tenants TenantMembers Users Projects ProjectMembers WorkItems WorkflowStatuses ProjectStages TimeEntries PlannedLeaves Holidays WorkItemComments Conversations ConversationMembers ChatMessages ChecklistItems TaskDependencies Teams TeamMembers"
# The earlier app's own machinery: sign-ins, keys, queues, logs, caches, read marks. Nobody typed these.
OWN="__EFMigrationsHistory RefreshTokens UserSessions UserLogins MfaRecoveryCodes PasswordHistories PasskeyChallenges PasskeyCredentials DeviceLoginRequests StepUpGrants SessionApprovals DataProtectionKeys IdempotencyRecords
 PushSubscriptions EmailLogs EmailSuppressions Plans PlanFeatures FeatureFlags PlatformSettings Subscriptions InvoiceSequences Notifications NotificationPreferences NotificationMutes NotificationTunings WorkspaceNotificationDefaults
 UserUiPreferences SetupCheckDismissals ReminderSettings ReminderSuggestions StageAutoStarts LoadSignals AiSearchChunks AiCreditAccounts AiCreditBudgets AiCreditBudgetHolds AiCreditBudgetUsages AiCreditEntries AiCreditReservations AiEvaluationRuns
 AiForecastSnapshots AiJobs AiProviderConsents AiSchedules AiUserProfiles AgentBotWorkers AgentPersonalSettings AgentWorkspaceSettings AgentRuns MeetingBotIdentities ChatMentions ChatDeviceKeys ChatKeyBackups ChatUserStatuses DocumentViews
 OAuthClients OAuthCodes OAuthGrants ProviderOAuthAttempts SlackOAuthAttempts SlackEventReceipts WhatsAppInboundReceipts WhatsAppDeliveries WebhookDeliveries IncomingWebhookEvents BillingEvents ApiKeys AutomationRuns PersonalFileDeletions"
in_list() { tr -s ' \n' ',' <<<"$1" | sed "s/,*\$//; s/[^,]*/'&'/g"; }
{
cat <<SQL
select format('select %L, %L, count(*) from %I x where %s %s having count(*)>0;', t.table_name, case when t.table_name in ($(in_list "$OWN")) then 'own' else 'work' end, t.table_name,
  case when exists (select 1 from information_schema.columns c where c.table_schema='public' and c.table_name=t.table_name and c.column_name='IsDeleted') then 'not "IsDeleted"' else 'true' end,
  case when t.table_name ~ '^legacy_' then format('and not exists (select 1 from %I n where n."Id"=x."Id")', case when t.table_name ~ 'Comments$' then 'WorkItemComments' when t.table_name ~ 'Attachments$' then 'WorkItemAttachments' else 'WorkItems' end) else '' end)
from information_schema.tables t where table_schema='public' and table_type='BASE TABLE' and table_name not in ($(in_list "$DONE")) order by table_name \\gexec
SQL
} | old > "$W/tables"
about() { case $1 in
  Attachments|WorkItemAttachments) echo "files on projects and tasks (the files themselves are on the earlier site's disk, not in the database)";; ChatAttachments) echo "files and voice notes in chat (same; only the names came over)";;
  Documents|DocumentVersions|DocumentSections|DocumentFiles) echo "the document library";; Notes) echo "personal and shared notes";; Reminders) echo "reminders";; Milestones) echo "milestones of projects";; Sprints) echo "sprints";;
  ProjectGroups) echo "groups that projects were sorted into";; Labels|TaskLabels) echo "labels on tasks";; CustomField*) echo "extra fields on tasks";;
  ChatReactions) echo "reactions to messages";; ChatPolls|ChatPollVotes) echo "polls in chat";; ChatSavedMessages|ChatScheduledMessages) echo "saved or planned messages";; ProjectMeetings|WorkspaceMeetings|WorkspaceMeetingAttendees|Meeting*) echo "meetings, minutes and who came";;
  Activities|TaskChanges|StageIssueEvents|DueDateChanges|AuditLogs) echo "history: who changed what and when";; Vault*) echo "the password vault";; Support*|Desk*) echo "customer support tickets and chats";; Release*|Test*) echo "releases and test runs";;
  Approval*) echo "approvals";; Attendance*|TimesheetApprovals) echo "attendance and approved timesheets";; TaskRecurrences|TaskOccurrences) echo "repeating tasks";; TaskWatchers) echo "who follows a task";; Ai*|Agent*) echo "assistant chats, memories and suggestions";;
  Invoices|UpiPayments) echo "paid invoices and payments: keep these for the accounts";; UserConsents) echo "agreements people accepted: keep as proof";; TenantInvitations) echo "invitations not used yet";; PersonalResumes|ResumeVersions) echo "resumes";;
  Automation*|WorkflowDefinitions|WorkRoutingRules|SlaPolicies) echo "automatic rules";; legacy_*) echo "rows from before an older clean-up that never made it to the present tables";; *) echo "";; esac; }
echo; echo "== In the earlier database with no place in the new app (all workspaces, deleted rows not counted)"
while read -r t kind c; do if [ "$kind" = work ]; then a=$(about "$t"); echo "  $t $c${a:+: $a}"; fi; done < "$W/tables"
awk '$2=="work"{w++;r+=$3} $2=="own"{o++;q+=$3} END{printf "  Together: %d tables, %d rows. Besides these, %d tables with %d rows of the earlier app'"'"'s own records (sign-ins, logs, settings).\n",w,r,o,q}' "$W/tables"

P=$(grep -c '^  PROBLEM' "$W/out" || true)
echo
if [ "$P" -gt 0 ]; then echo "RESULT: $P kinds of PROBLEM. Do not delete the earlier database."; exit 1; fi
echo "RESULT: no problems. Everything that is different is listed above with its reason. Read the list of tables with no place before deleting anything."
REMOTE
if [ -n "${LOCAL:-}" ]; then bash -s <<<"$BODY"; else
  PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null)}"
  gcloud --project "$PROJECT_ID" --quiet compute ssh pt-app --zone asia-south1-a --command 'sudo bash -s' <<<"$BODY"
fi
