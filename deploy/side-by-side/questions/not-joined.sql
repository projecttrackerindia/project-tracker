-- Who was invited and hasn't joined: for the owner, before a reminder is sent. Prints addresses, so don't keep the answer anywhere.
select row_number() over (order by w."Name", u."Email"), left(w."Name", 26), u."Email", 'role ' || m."Role", 'invited ' || coalesce(to_char(m."InvitedAt", 'DD Mon YY'), 'never'), 'made ' || to_char(m."CreatedAt", 'DD Mon YY'), 'reminded ' || coalesce(to_char(m."InviteRemindedAt", 'DD Mon'), 'no'),
  'by ' || coalesce((select split_part(u2."Name", ' ', 1) from "Members" i join "Users" u2 on u2."Id" = i."UserId" where i."Id" = m."InvitedByMemberId"), '-'), case when exists (select 1 from "Members" a where a."UserId" = m."UserId" and a."Status" = 1) then 'ACTIVE ELSEWHERE' else '' end,
  (select count(*) from "Members" a where a."WorkspaceId" = w."Id" and a."Status" = 1) || ' active there'
from "Members" m join "Users" u on u."Id" = m."UserId" join "Workspaces" w on w."Id" = m."WorkspaceId" where m."Status" = 0 order by 1;
