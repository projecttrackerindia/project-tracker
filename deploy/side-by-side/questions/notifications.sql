-- Why notifications do or don't arrive. Numbers and kinds only: no names, addresses, texts or device addresses.
select 'browsers and phones that can be reached: kind, count, used in the last day', case when "Endpoint" like 'https://%' then split_part("Endpoint", '/', 3) else 'android app' end, count(*), count(*) filter (where "LastUsedAt" > now() - interval '1 day') from "PushDevices" group by 2;
select 'people with a device', count(distinct "MemberId") from "PushDevices";
select 'quiet choice: mode (0 after work, 1 own hours, 2 never), messages come through, calls come through, people', "Quiet", "MentionsThrough", "CallsThrough", count(*) from "AlertChoices" group by 2, 3, 4;
select 'last 3 days, India time: kind, at, has a device', n."Kind", to_char(n."CreatedAt" at time zone 'Asia/Kolkata', 'Dy HH24:MI'), exists (select 1 from "PushDevices" d where d."MemberId" = n."RecipientMemberId") from "Notifications" n where n."CreatedAt" > now() - interval '3 days' order by n."CreatedAt" desc limit 25;
select 'holidays this week', to_char("Date", 'Dy DD Mon'), count(*) from "Holidays" where "Date" between current_date - 2 and current_date + 7 group by 2;
