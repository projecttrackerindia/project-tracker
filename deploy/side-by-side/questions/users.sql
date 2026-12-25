-- How many people use it, and what the assistant costs. Numbers only, no names or addresses.
select 'workspaces', count(*), 'with someone active in it', (select count(distinct "WorkspaceId") from "Members" where "Status" = 1) from "Workspaces";
select 'people who can sign in', count(distinct "UserId") from "Members" where "Status" = 1;
select 'invited, not joined', count(*) from "Members" where "Status" = 0;
select 'used it: today, 7 days, 30 days', count(distinct "UserId") filter (where "LastUsedAt" > now() - interval '1 day'), count(distinct "UserId") filter (where "LastUsedAt" > now() - interval '7 days'), count(distinct "UserId") filter (where "LastUsedAt" > now() - interval '30 days') from "SignInSessions";
select 'workspace sizes (people)', string_agg(n::text, ', ' order by n desc) from (select count(*) n from "Members" where "Status" = 1 group by "WorkspaceId") x;
select 'assistant this month: requests, dollars, dollars per request', coalesce(sum("Requests"), 0), round(coalesce(sum("CostMicroUsd"), 0) / 1e6, 3), round(sum("CostMicroUsd") / 1e6 / nullif(sum("Requests"), 0), 4) from "AiUsage" where "Day" >= date_trunc('month', now());
select 'subscriptions', "Status", count(*) from "Subscriptions" group by 2;
