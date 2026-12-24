-- Only reads. Run it on the live database BEFORE the release with the migration SecAccess: any row it finds would stop that migration.
-- The same list is in the migration (Links). Columns that this database doesn't have yet are skipped.
do $$
declare l text; p text[]; n bigint; bad int := 0;
begin
  foreach l in array array[
    'ProjectMembers.MemberId.Members',
    'Projects.LeadMemberId.Members',
    'Tasks.AssigneeMemberId.Members',
    'Tasks.CreatedByMemberId.Members',
    'Tasks.DeletedByMemberId.Members',
    'Comments.AuthorMemberId.Members',
    'TimeEntries.MemberId.Members',
    'RunningTimers.MemberId.Members',
    'Timesheets.MemberId.Members',
    'Timesheets.ReviewerMemberId.Members',
    'LeaveRequests.MemberId.Members',
    'LeaveRequests.ApproverMemberId.Members',
    'LeaveLines.MemberId.Members',
    'LeaveLines.ByMemberId.Members',
    'ConversationMembers.MemberId.Members',
    'Conversations.LeftMemberId.Members',
    'Conversations.CreatedByMemberId.Members',
    'Messages.AuthorMemberId.Members',
    'Messages.PinnedByMemberId.Members',
    'MessageReactions.MemberId.Members',
    'MessageMentions.MemberId.Members',
    'ThreadSeen.MemberId.Members',
    'Attachments.UploaderMemberId.Members',
    'Notifications.RecipientMemberId.Members',
    'Members.ReportsToMemberId.Members',
    'Members.BackupApproverMemberId.Members',
    'Members.InvitedByMemberId.Members',
    'Teams.HeadMemberId.Members',
    'TaskRepeats.AssigneeMemberId.Members',
    'TaskRepeats.CreatedByMemberId.Members',
    'PushDevices.MemberId.Members',
    'PresenceChoices.MemberId.Members',
    'AlertChoices.MemberId.Members',
    'ReturnWatches.WatcherMemberId.Members',
    'ReturnWatches.TargetMemberId.Members',
    'MeetConnections.MemberId.Members',
    'AiUsage.MemberId.Members',
    'ProjectMembers.ProjectId.Projects',
    'Tasks.ProjectId.Projects',
    'TimeEntries.ProjectId.Projects',
    'TaskRepeats.ProjectId.Projects',
    'Conversations.ProjectId.Projects',
    'ChecklistItems.TaskId.Tasks',
    'Comments.TaskId.Tasks',
    'TaskDependencies.TaskId.Tasks',
    'TaskDependencies.DependsOnTaskId.Tasks',
    'TimeEntries.TaskId.Tasks',
    'RunningTimers.TaskId.Tasks',
    'TaskEvents.TaskId.Tasks',
    'TaskLabels.TaskId.Tasks',
    'Attachments.TaskId.Tasks',
    'Tasks.ParentTaskId.Tasks',
    'ConversationMembers.ConversationId.Conversations',
    'Messages.ConversationId.Conversations',
    'MessageMentions.ConversationId.Conversations',
    'ThreadSeen.ConversationId.Conversations',
    'Attachments.ConversationId.Conversations']
  loop
    p := string_to_array(l, '.'); -- table, column, what it points at
    continue when not exists (select 1 from information_schema.columns where table_schema = 'public' and table_name = p[1] and column_name = p[2]);
    execute format('select count(*) from %I x where x.%I is not null and not exists (select 1 from %I y where y."Id" = x.%I and y."WorkspaceId" = x."WorkspaceId")', p[1], p[2], p[3], p[2]) into n;
    if n > 0 then bad := bad + 1; raise notice '%.%: % rows point at something in % that is missing or in another workspace', p[1], p[2], n, p[3]; end if;
  end loop;
  raise notice '%', case when bad = 0 then 'All links are fine.' else 'The migration would stop.' end;
end $$;
