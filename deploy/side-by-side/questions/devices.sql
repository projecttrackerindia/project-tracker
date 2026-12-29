-- Which devices can be told, and whether they belong to the same person and workspace. Codes only: no names, addresses or device addresses.
select case when d."Endpoint" like 'https://%' then split_part(d."Endpoint", '/', 3) else 'android app' end as kind, to_char(d."LastUsedAt" at time zone 'Asia/Kolkata', 'DD Mon HH24:MI') as last_used,
  'person ' || left(md5(m."UserId"::text), 4), 'workspace ' || left(md5(m."WorkspaceId"::text), 4), 'workspaces of this person: ' || (select count(*) from "Members" x where x."UserId" = m."UserId" and x."Status" = 1)
from "PushDevices" d join "Members" m on m."Id" = d."MemberId" order by d."LastUsedAt" desc;
