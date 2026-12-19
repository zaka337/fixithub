# Requirement to test mapping (extended features)

Test files: `S` = `tests/FixItHub.Tests/Services/`, `C` = `Components/UiComponentTests.cs`, `A` = `Api/AssistantAndCacheApiTests.cs`.

| Requirement | Test name (class) |
|---|---|
| Strategy selection by an injected selector | `Selector_ChoosesRemote_WhenTheNetworkAndTheApiAreAvailable_AndLocalWhenOffline`, `Selector_UsesLocal_WhileTheApiIsInItsCoolDown_ButARefreshTriesTheApiAgain` (S ClientReadStrategyTests) |
| Timeout falls back to a labelled cache | `ATimeout_FallsBackToTheSavedCopy_ClearlyLabelledStale_WithItsTimestamp` |
| No local data: empty-state message | `LocalStrategy_WithNothingSaved_ReturnsAnEmptyListWithAnExplanation_NotAnError`, `ListPanel_WithNoLocalData_ShowsTheEmptyStateMessage_NotAnEndlessSpinner` (C) |
| 401/403 follow the login / access-denied flow | `AFailedAuthenticationOrAuthorization_IsNeverHiddenBehindCachedData` (401, 403) |
| Cached records scoped to the user | `TheClientCache_IsPerUser_AndExpiryIsReportedAsExpired_NotMissing` |
| Decorator keeps value, exception, cancellation | `Decorator_LogsOperationSourceOutcomeAndTime_AndReturnsTheSameValue`, `Decorator_LogsAFailureAndAnException_WithoutChangingThem`, `Decorator_PreservesCancellation` |
| DTO carries source, timestamp, stale | `DataSourceBadge_LabelsEachSource`, `ListPanel_WhenOffline_ShowsTheStaleLabelWithTheRetrievalTime_AndTheOfflineBanner` (C) |
| Client cache hit / miss / expiry (fake clock) | `AFreshCacheEntry_AnswersARepeatedRead_WithoutCallingAnyStrategy`, `AnExpiredEntry_IsRefreshedFromTheApi_WhileOnline` |
| Refresh bypasses the cache | `Refresh_BypassesAFreshCacheEntry`, `RefreshButton_AsksTheReaderToBypassTheCache` (C) |
| Logout clears read data, keeps unsynchronized work | `LoggingOut_ClearsReadData_ButKeepsTheUsersUnsynchronizedWork` |
| Mutation invalidates cached reads | `ASuccessfulMutation_InvalidatesTheListsAndTheDetail_ButAFailedOneDoesNot` |
| Catalogue cache hit/miss/db-call counts | `Catalogue_MissReadsTheDatabaseOnce_ThenHitsServeFromTheCache` (S ServerCacheTests), `TheCategoryCatalogue_IsCached_AndAnAdminChangeShowsImmediately` (A CacheApiTests) |
| Catalogue expiry (configurable) | `Catalogue_EntryExpiresAfterTheConfiguredPeriod_ThenTheDatabaseIsReadAgain` |
| Filters/scope in cache keys | `Catalogue_KeyContainsTheFilter_SoTheCoordinatorsFullListNeverReachesOtherRoles`, `Summary_IsForTheCoordinatorOnly_AndNeverTouchesTheCacheForOthers` |
| Invalidate after commit only | `CreatingACategory_InvalidatesTheCatalogue_AfterTheCommit`, `AFailedSave_NeverInvalidatesTheCache` |
| Redis summary cache, hit and miss | `Summary_MissReadsTheDatabaseAndFillsRedis_ThenTheNextReadIsAHit`, `TheCoordinatorSummary_IsCached_ThenInvalidatedByARequestChange` (A) |
| Redis down: fall back to the database with diagnostics | `Summary_WhenRedisIsUnavailable_TheDatabaseAnswers_AndTheFailureIsReported`, `Invalidator_ClearsBothCaches_AndARedisFailureDoesNotFailTheOperation` |
| Diagnostics endpoint restricted | `TheDiagnosticsEndpoint_IsForTheCoordinatorOnly` (A) |
| Health / readiness endpoints | `HealthEndpoints_ReportLivenessAndReadiness` (A) |
| Authorized AI context only | `Retrieval_UsesOnlyTheCallersScope_AndNeverLoadsAnotherUsersRequest`, `ATechnician_IsGroundedOnlyInTheirAssignedWork` (A) |
| Unauthorized data never reaches the AI | `UnauthorizedData_NeverReachesTheProvider`, `TypingAnotherPersonsRequestId_DoesNotBringItIntoTheContext_AndIsReportedAsDenied`, `ATypedRequestIdOfAnotherResident_IsDenied_AndNoDataOfThatRequestIsReturned` (A) |
| Unsupported question: insufficient answer | `AnUnsupportedQuestion_SaysTheRecordsAreInsufficient_WithoutCallingTheProvider`, `AQuestionTheRecordsCannotAnswer_IsAnsweredAsInsufficient` (A) |
| Citations validated against the turn's context | `ACitationThatWasNotInThisTurnsContext_IsRemoved_AndAnUncitedAnswerBecomesInsufficient`, `AnAnswer_IsStoredWithValidatedSources_AndRenumberedCitations` |
| Conversation ownership | `AConversation_BelongsToItsOwner_Everywhere`, `ConversationsBelongToTheirOwner_OnEveryEndpoint` (A) |
| Citation follow-up re-checks access | `FollowingAnOlderCitation_ChecksAccessAgain`, `FollowingACitation_ChecksAccessAgain_AndTheAssistantNeedsASignedInUser` (A) |
| Persisted history | `AResident_GetsAGroundedAnswer_AboutTheirOwnRequest_WithSourcesAndPersistedHistory` (A), `Assistant_ShowsPersistedHistory_WithSources_AndSafelyRenderedMarkdown` (C) |
| Failure keeps the question; retry without duplicates | `WhenTheProviderFails_TheQuestionIsSaved_NoAnswerIsInvented_AndARetryDoesNotDuplicateIt`, `ARetryWithTheSameMessageId_ReturnsTheSameTurn_AndDoesNotDuplicateMessages` (A), `Assistant_WhenSendingFails_KeepsTheQuestion_ShowsRetry_AndTheRetryReusesTheSameMessageId` (C) |
| Input disabled while sending | `Assistant_DisablesTheInputWhileASendIsInFlight` (C) |
| Bounded sizes | `QuestionLength_IsBounded`, `Retrieval_IsBounded_ByCharactersAndItemCount` |
| Prompt-injection case | `ARecordContainingAnInstruction_IsHandedToTheModelAsEvidence_NotAsInstructions`, `ARequestWhoseTextTriesToHijackTheAssistant_IsOnlyEvidence_AndTheAccessRulesStillHold` (A) |
| Markdown: raw HTML disabled, unsafe links blocked | `Markdown_DisablesRawHtml_RemovesUnsafeLinksAndImages_AndKeepsSafeOnes` |
| Loading, spinner always stops, failed API and retry | `ListPanel_ShowsTheSpinnerWhileLoading_ThenTheItemsAndTheRemoteBadge`, `ListPanel_WhenTheApiFails_ShowsTheError_StopsTheSpinner_AndRetryLoadsAgain`, `ListPanel_ThrownException_StillStopsTheSpinner` (C) |
| Conversation list component | `ConversationList_RaisesSelectAndDelete_WithTheRightIdentifier` (C) |

Counts: 39 service tests with Moq / fake time (S), 11 bUnit tests (C), 12 API tests for the new modules (A), plus the 75 original tests.
