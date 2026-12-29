// Fills one workspace with invented data at scale, straight in the database, for speed checks. Never run it against real data.
// Usage: DB=project_tracker_scale API_URL=http://localhost:5096 node big.mjs   → prints the sign-in addresses, saves them to $UI_DIR/big.json
// Sizes can be changed: PEOPLE=400 PROJECTS=300 TASKS=20000 TIMES=60000 CHATS=200 MESSAGES=30000
import pg from 'pg'
import fs from 'node:fs'
const BROWSER = 'pt_browser=' + 'e'.repeat(43) // sign-in codes work only in the browser that asked for them
const OUT = process.env.UI_DIR ?? '/tmp/ui-scale'; fs.mkdirSync(OUT, { recursive: true })
const API = (process.env.API_URL ?? 'http://localhost:5096') + '/api'
const n = (k, d) => Number(process.env[k] ?? d)
const PEOPLE = n('PEOPLE', 400), PROJECTS = n('PROJECTS', 300), TASKS = n('TASKS', 20000), TIMES = n('TIMES', 60000), CHATS = n('CHATS', 200), MESSAGES = n('MESSAGES', 30000)
const pool = new pg.Pool({ host: 'localhost', port: 5432, database: process.env.DB ?? 'project_tracker_scale', user: 'postgres', password: 'postgres', max: 2 })
const tag = Date.now().toString(36)
const call = async (method, path, body, token) => { const r = await fetch(API + path, { method, headers: { cookie: BROWSER, 'content-type': 'application/json', ...(token ? { authorization: 'Bearer ' + token } : {}) }, body: body && JSON.stringify(body) }); if (!r.ok) throw new Error(path + ' ' + r.status + ' ' + await r.text()); const t = await r.text(); return t ? JSON.parse(t) : null }
export const login = async (email, extra = {}) => {
  const after = Date.now() - 50; await call('POST', '/auth/start', { email })
  for (let i = 0; i < 50; i++) {
    const r = (await pool.query(`select "HtmlBody","CreatedAt" from "OutboxEmails" where "To"=$1 and "Subject" ilike '%code%' order by "CreatedAt" desc limit 1`, [email])).rows[0]
    if (r && +new Date(r.CreatedAt) > after) { let s = await call('POST', '/auth/verify', { email, code: /letter-spacing:8px">(\d{6})</.exec(r.HtmlBody)[1], ...extra }); if (s.ticket) s = await call('POST', '/auth/join', { ticket: s.ticket, id: s.invitations[0].id, name: extra.name }); return { t: s.accessToken, id: s.me.memberId, ws: s.me.workspaceId, email } }
    await new Promise(r => setTimeout(r, 100))
  }
  throw new Error('no code')
}
const owner = await login(`owner.${tag}@big.test`, { name: 'Ananya Rao', workspaceName: 'Big Studio', acceptTerms: true })
const sql = (q, v = [owner.ws]) => pool.query(q, v)
await sql(`update "Workspaces" set "GrantedPlan"='enterprise' where "Id"=$1`)
const rnd = (k, col = 'i') => `(('x'||substr(md5(${col}::text||'${k}'),1,8))::bit(32)::bigint)` // the same numbers on every run
const pick = (list, by) => `(array[${list.map(x => `'${x}'`).join(',')}])[1+${by}%${list.length}]`
const FIRST = ['Priya', 'Arjun', 'Meera', 'Karan', 'Divya', 'Rohan', 'Sneha', 'Vikram', 'Lakshmi', 'Imran', 'Anjali', 'Suresh', 'Kavya', 'Nikhil', 'Fatima', 'Rahul', 'Pooja', 'Aditya', 'Neha', 'Sanjay']
const LAST = ['Sharma', 'Iyer', 'Reddy', 'Khan', 'Patel', 'Nair', 'Singh', 'Das', 'Gupta', 'Menon', 'Joshi', 'Rao', 'Verma', 'Pillai', 'Bose', 'Naidu', 'Kulkarni', 'Chopra', 'Mishra']
const COLORS = ['#CDBEFF', '#8DE5BE', '#FFD54A', '#FF8A65', '#F7A8D0', '#9AD0F5']
// People 1 to 5 are admins under the owner, 6 to 45 are leads, the rest report to a lead.
await sql(`create table if not exists big_p(i int, u uuid, m uuid)`, []); await sql('truncate big_p', [])
await sql(`insert into big_p select 0,(select "UserId" from "Members" where "Id"=$1),$1::uuid union all select i,gen_random_uuid(),gen_random_uuid() from generate_series(1,$2::int) i`, [owner.id, PEOPLE - 1])
await sql(`insert into "Users"("Id","Email","Name","CreatedAt") select u,'p'||i||'.${tag}@big.test',${pick(FIRST, 'i')}||' '||${pick(LAST, '(i/3+i)')},now()-interval '90 days' from big_p where i>0`, [])
await sql(`insert into "Members"("Id","WorkspaceId","UserId","Role","Status","Title","ReportsToMemberId","WeeklyHours","AvatarColor","ThemeOptOut","WhatsAppOptIn","CreatedAt")
  select m,$1,u,case when i<=5 then 2 when i<=45 then 1 else 0 end,1,${pick(['Developer', 'Designer', 'Tester', 'Analyst', 'Support'], 'i')},
  (select b.m from big_p b where b.i=case when p.i<=5 then 0 when p.i<=45 then 1+p.i%5 else 6+p.i%least(40,greatest(1,$2::int-7)) end),40,${pick(COLORS, 'i')},false,false,now()-interval '90 days' from big_p p where i>0`, [owner.ws, PEOPLE])
await sql(`create table if not exists big_j(i int, id uuid, chat uuid)`, []); await sql('truncate big_j', [])
await sql(`insert into big_j select i,gen_random_uuid(),gen_random_uuid() from generate_series(1,$1::int) i`, [PROJECTS])
const some = (count, k) => `(select m from big_p b where b.i=${rnd(k, 'big_j.i')}%${count})`
await sql(`insert into "Projects"("Id","WorkspaceId","Name","Key","Goal","Color","LeadMemberId","StartDate","EndDate","HoursBudget","NextTaskNumber","CreatedAt")
  select id,$1,${pick(['Mobile app', 'Partner onboarding', 'Website refresh', 'Payments', 'Data platform', 'Customer support', 'Hiring', 'Warehouse', 'Marketing', 'Compliance'], 'i')}||' '||i,'P'||i,'A goal that says what done looks like for this piece of work',${pick(COLORS, 'i')},
  ${some(Math.min(46, PEOPLE), 'lead')},current_date-(${rnd('s')}%90)::int,current_date+(${rnd('e')}%120)::int-20,case when i%3=0 then 200+i end,100000,now()-interval '80 days' from big_j`)
await sql(`insert into "ProjectMembers"("ProjectId","MemberId","WorkspaceId") select distinct p."Id",x.m,$1::uuid from "Projects" p join big_j j on j.id=p."Id" cross join lateral (select p."LeadMemberId" m union select b.m from generate_series(0,9) g join big_p b on b.i=(j.i*13+g*7)%${PEOPLE}) x where p."WorkspaceId"=$1`)
const WORDS = [['Fix', 'Write', 'Review', 'Design', 'Test', 'Plan', 'Update', 'Collect'], ['the login page', 'partner documents', 'release notes', 'the pricing table', 'refund matching', 'the weekly import', 'offline sync', 'the staging server', 'onboarding emails'], ['for launch', 'on older phones', 'before month end', 'with the partner', 'for the board', 'in Hindi and Tamil']]
await sql(`insert into "Tasks"("Id","WorkspaceId","ProjectId","Number","Title","Description","Status","Priority","AssigneeMemberId","CreatedByMemberId","StartDate","DueDate","EstimateHours","SortOrder","CompletedAt","CreatedAt","UpdatedAt")
  select gen_random_uuid(),$1::uuid,j.id,i,w||' #'||i,'What to check, who asked for it and how we will know it is finished.',st,${rnd('p')}%3,case when i%9=0 then null else (select m from big_p b where b.i=(j.n*13+(${rnd('g', 't.i')}%10)*7)%${PEOPLE}) end,$2::uuid,
  case when i%2=0 then due-(${rnd('l')}%9)::int end,case when i%8=0 then null else due end,1+i%16,i,case when st=3 then now()-((${rnd('c')}%(60*24))||' hours')::interval end,now()-interval '70 days',now()-((${rnd('u')}%5000)||' minutes')::interval
  from (select i,${pick(WORDS[0], rnd('a'))}||' '||${pick(WORDS[1], rnd('b'))}||' '||${pick(WORDS[2], rnd('d'))} w,case when ${rnd('st')}%100<62 then 3 when ${rnd('st')}%100<82 then 0 when ${rnd('st')}%100<93 then 1 else 2 end st,
  current_date+case when ${rnd('st')}%100<62 then -(${rnd('due')}%100)::int else (${rnd('due')}%110)::int-8 end due from generate_series(1,${TASKS}) i) t join (select i n,id from big_j) j on j.n=1+t.i%${PROJECTS}`, [owner.ws, owner.id])
await sql(`insert into "ChecklistItems"("Id","WorkspaceId","TaskId","Text","Done","SortOrder") select gen_random_uuid(),$1::uuid,"Id",'Step '||g,g=1,g from "Tasks" cross join generate_series(1,3) g where "WorkspaceId"=$1 and "Number"%4=0`)
await sql(`insert into "TimeEntries"("Id","WorkspaceId","MemberId","TaskId","ProjectId","Date","Minutes","Note","Source","CreatedAt")
  select gen_random_uuid(),$1::uuid,p.m,t."Id",t."ProjectId",current_date-(${rnd('day')}%${Math.max(7, Math.round(TIMES / PEOPLE / 2))})::int,30+${rnd('min')}%240,'',i%2,now() from generate_series(1,${TIMES}) i join (select i n,m from big_p) p on p.n=i%${PEOPLE}
  join (select "Id","ProjectId",row_number() over () r from "Tasks" where "WorkspaceId"=$1) t on t.r=1+${rnd('t')}%${TASKS}`)
await sql(`insert into "Timesheets"("Id","WorkspaceId","MemberId","WeekStart","Status","SubmittedAt","ReviewerMemberId","ReviewNote") select gen_random_uuid(),$1::uuid,m."Id",date_trunc('week',now())::date-7*w,case when w=0 then 1 else 2 end,now(),m."ReportsToMemberId",'' from "Members" m cross join generate_series(0,3) w where m."WorkspaceId"=$1 and m."ReportsToMemberId" is not null and (w>0 or abs(hashtext(m."Id"::text))%3=0)`)
await sql(`insert into "LeaveRequests"("Id","WorkspaceId","MemberId","Type","StartDate","EndDate","Status","ApproverMemberId","DecisionNote","CreatedAt") select gen_random_uuid(),$1::uuid,m."Id",abs(hashtext(m."Id"::text))%4,d,d+case when abs(hashtext(m."Id"::text))%4=2 then 0 else 2 end,case when g=1 then 0 else 1 end,m."ReportsToMemberId",'',now()
  from "Members" m cross join generate_series(0,2) g cross join lateral (select current_date-30+g*30+abs(hashtext(m."Id"::text||g))%28 d) x where m."WorkspaceId"=$1 and m."ReportsToMemberId" is not null`)
await sql(`insert into "Holidays"("Id","WorkspaceId","Name","Date","IsDayOff") select gen_random_uuid(),$1::uuid,'Holiday '||g,make_date(extract(year from now())::int,1+g%12,1+(g*7)%27),true from generate_series(1,60) g`)
// Everyone's chats: the owner is in all of them. Two in three belong to projects, the rest are one to one.
const inProjects = Math.min(PROJECTS, Math.round(CHATS * 2 / 3))
await sql(`insert into "Conversations"("Id","WorkspaceId","Kind","ProjectId","Title","CreatedAt") select chat,$1::uuid,0,id,'',now()-interval '80 days' from big_j where i<=${inProjects}`)
await sql(`insert into "ConversationMembers"("ConversationId","MemberId","WorkspaceId","LastReadAt") select j.chat,m."MemberId",$1::uuid,now()-interval '2 days' from big_j j join "ProjectMembers" m on m."ProjectId"=j.id where j.i<=${inProjects} union select chat,$2::uuid,$1::uuid,now()-interval '2 days' from big_j where i<=${inProjects}`, [owner.ws, owner.id])
await sql(`with c as (select gen_random_uuid() id,m from big_p where i between 1 and ${Math.min(CHATS - inProjects, PEOPLE - 1)}), a as (insert into "Conversations"("Id","WorkspaceId","Kind","Title","CreatedAt") select id,$1::uuid,1,'',now()-interval '80 days' from c)
  insert into "ConversationMembers"("ConversationId","MemberId","WorkspaceId","LastReadAt") select id,m,$1::uuid,now() from c union all select id,$2::uuid,$1::uuid,now()-interval '2 days' from c`, [owner.ws, owner.id])
// Texts are encrypted with the workspace's own key, so a few go through the API and their sealed text is shared by the rest.
const chat = (await sql(`select "ConversationId" id from "ConversationMembers" where "MemberId"=$1 limit 1`, [owner.id])).rows[0].id
for (const body of ['Morning. The build is out.', 'Testing it on my phone now.', 'Found one issue with the cart, adding a task.', 'Thanks, picking it up.', 'Can we do a quick call at 4?', 'The partner sent the documents. I will check them today and write back.']) await call('POST', `/conversations/${chat}/messages`, { body }, owner.t)
await sql(`with s as (select "BodyCipher" b,row_number() over () r from "Messages" where "WorkspaceId"=$1), c as (select "ConversationId" c,"MemberId" m,row_number() over (order by "ConversationId","MemberId") r,count(*) over () n from "ConversationMembers" where "WorkspaceId"=$1)
  insert into "Messages"("Id","WorkspaceId","ConversationId","AuthorMemberId","BodyCipher","CreatedAt") select gen_random_uuid(),$1::uuid,c.c,c.m,s.b,now()-((${rnd('mt')}%100000)||' minutes')::interval from generate_series(1,${MESSAGES}) i join c on c.r=1+${rnd('mc')}%c.n join s on s.r=1+i%6`)
await sql(`insert into "Notifications"("Id","WorkspaceId","RecipientMemberId","Kind","Title","Body","Link","CreatedAt","ReadAt") select gen_random_uuid(),$1::uuid,p.m,${pick(['assigned', 'mention', 'comment', 'approve-timesheet', 'leave-approved'], 'i')},'Update '||i,'Something changed','/tasks',now()-(i||' minutes')::interval,case when i%20>0 then now() end from generate_series(1,${Math.min(20000, TASKS)}) i join (select i n,m from big_p) p on p.n=case when i%10=0 then 0 else i%${PEOPLE} end`)
await sql('drop table big_p, big_j', []); await sql('vacuum analyze', [])
const emails = { owner: owner.email, admin: `p1.${tag}@big.test`, lead: `p${Math.min(6, PEOPLE - 1)}.${tag}@big.test`, dev: `p${Math.min(60, PEOPLE - 1)}.${tag}@big.test` }
fs.writeFileSync(OUT + '/big.json', JSON.stringify({ ws: owner.ws, emails })); console.log(emails)
await pool.end()
