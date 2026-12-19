# Test report

Command: `dotnet test --project tests/FixItHub.Tests` (no containers, no internet, no paid AI service needed).

Result: **137 passed, 0 failed, 0 skipped** (.NET 10.0.401, Windows 11).

New in this release: service tests (xUnit + Moq, `Services/`), component tests (bUnit, `Components/`) and API integration tests (`Api/AssistantAndCacheApiTests.cs`). The earlier the original version tests remain and pass.

| Test class | Tests |
|---|---|
| AssistantServiceTests | 15 |
| ClientReadStrategyTests | 15 |
| ServerCacheTests | 9 |
| MaintenanceRequestTests | 9 |
| UiComponentTests | 11 |
| OfflineTests | 12 |
| ClientAgainstApiTests | 5 |
| RefreshingBearerHandlerTests | 8 |
| AssistantApiTests | 8 |
| CacheApiTests | 4 |
| AuthApiTests | 11 |
| CatalogApiTests | 5 |
| ReportCountsTests | 1 |
| ReportChangesTests | 1 |
| QueryEvidenceTests | 1 |
| SyncApiTests | 6 |
| RequestWorkflowApiTests | 16 |

## All test names

### AssistantServiceTests

* `Retrieval_UsesOnlyTheCallersScope_AndNeverLoadsAnotherUsersRequest`
* `TypingAnotherPersonsRequestId_DoesNotBringItIntoTheContext_AndIsReportedAsDenied`
* `Retrieval_IsBounded_ByCharactersAndItemCount`
* `AnAnswer_IsStoredWithValidatedSources_AndRenumberedCitations`
* `ACitationThatWasNotInThisTurnsContext_IsRemoved_AndAnUncitedAnswerBecomesInsufficient`
* `AnUnsupportedQuestion_SaysTheRecordsAreInsufficient_WithoutCallingTheProvider`
* `UnauthorizedData_NeverReachesTheProvider`
* `AskingOnlyAboutAnotherUsersRequest_GivesTheDeniedAnswer_AndCallsNoProvider`
* `AConversation_BelongsToItsOwner_Everywhere`
* `WhenTheProviderFails_TheQuestionIsSaved_NoAnswerIsInvented_AndARetryDoesNotDuplicateIt`
* `ARecordContainingAnInstruction_IsHandedToTheModelAsEvidence_NotAsInstructions`
* `QuestionLength_IsBounded`
* `FollowingAnOlderCitation_ChecksAccessAgain`
* `Markdown_DisablesRawHtml_RemovesUnsafeLinksAndImages_AndKeepsSafeOnes`
* `SourcesJson_RoundTrips_ThroughTheStoredMessage`

### ClientReadStrategyTests

* `Selector_ChoosesRemote_WhenTheNetworkAndTheApiAreAvailable_AndLocalWhenOffline`
* `Selector_UsesLocal_WhileTheApiIsInItsCoolDown_ButARefreshTriesTheApiAgain`
* `LocalStrategy_WithNothingSaved_ReturnsAnEmptyListWithAnExplanation_NotAnError`
* `ATimeout_FallsBackToTheSavedCopy_ClearlyLabelledStale_WithItsTimestamp`
* `AFailedAuthenticationOrAuthorization_IsNeverHiddenBehindCachedData(status: 401)`
* `AFailedAuthenticationOrAuthorization_IsNeverHiddenBehindCachedData(status: 403)`
* `AFreshCacheEntry_AnswersARepeatedRead_WithoutCallingAnyStrategy`
* `AnExpiredEntry_IsRefreshedFromTheApi_WhileOnline`
* `Refresh_BypassesAFreshCacheEntry`
* `TheClientCache_IsPerUser_AndExpiryIsReportedAsExpired_NotMissing`
* `LoggingOut_ClearsReadData_ButKeepsTheUsersUnsynchronizedWork`
* `ASuccessfulMutation_InvalidatesTheListsAndTheDetail_ButAFailedOneDoesNot`
* `Decorator_LogsOperationSourceOutcomeAndTime_AndReturnsTheSameValue`
* `Decorator_LogsAFailureAndAnException_WithoutChangingThem`
* `Decorator_PreservesCancellation`

### ServerCacheTests

* `Catalogue_MissReadsTheDatabaseOnce_ThenHitsServeFromTheCache`
* `Catalogue_EntryExpiresAfterTheConfiguredPeriod_ThenTheDatabaseIsReadAgain`
* `Catalogue_KeyContainsTheFilter_SoTheCoordinatorsFullListNeverReachesOtherRoles`
* `CreatingACategory_InvalidatesTheCatalogue_AfterTheCommit`
* `AFailedSave_NeverInvalidatesTheCache`
* `Summary_MissReadsTheDatabaseAndFillsRedis_ThenTheNextReadIsAHit`
* `Summary_WhenRedisIsUnavailable_TheDatabaseAnswers_AndTheFailureIsReported`
* `Summary_IsForTheCoordinatorOnly_AndNeverTouchesTheCacheForOthers`
* `Invalidator_ClearsBothCaches_AndARedisFailureDoesNotFailTheOperation`

### MaintenanceRequestTests

* `ANewRequest_IsSubmitted_AndTrimsItsText`
* `MissingContent_IsAValidationError(title: "", description: "d", location: "l")`
* `MissingContent_IsAValidationError(title: "t", description: "", location: "l")`
* `MissingContent_IsAValidationError(title: "t", description: "d", location: " ")`
* `TheHappyPath_GoesSubmittedAssignedInProgressCompleted`
* `InvalidTransitions_AreConflicts`
* `OnlyTheAssignedTechnician_MayStartWorkOrCompleteIt`
* `Completion_NeedsASummaryAndAWorkUpdate`
* `WorkUpdates_NeedANote_AndNonNegativeMinutes`

### UiComponentTests

* `ListPanel_ShowsTheSpinnerWhileLoading_ThenTheItemsAndTheRemoteBadge`
* `ListPanel_WhenOffline_ShowsTheStaleLabelWithTheRetrievalTime_AndTheOfflineBanner`
* `ListPanel_WithNoLocalData_ShowsTheEmptyStateMessage_NotAnEndlessSpinner`
* `ListPanel_WhenTheApiFails_ShowsTheError_StopsTheSpinner_AndRetryLoadsAgain`
* `ListPanel_ThrownException_StillStopsTheSpinner`
* `RefreshButton_AsksTheReaderToBypassTheCache`
* `Assistant_ShowsPersistedHistory_WithSources_AndSafelyRenderedMarkdown`
* `Assistant_WhenSendingFails_KeepsTheQuestion_ShowsRetry_AndTheRetryReusesTheSameMessageId`
* `Assistant_DisablesTheInputWhileASendIsInFlight`
* `ConversationList_RaisesSelectAndDelete_WithTheRightIdentifier`
* `DataSourceBadge_LabelsEachSource`

### OfflineTests

* `ADraft_IsSavedAsPending_WithEveryRequiredField`
* `PendingWork_SurvivesClosingAndReopeningTheApp`
* `SavingOffline_RequiresASignedInUser`
* `SyncNow_SendsTheItem_AndMarksItSyncedOnlyAfterTheServerAcknowledges`
* `WhenTheApiIsUnreachable_TheItemStaysPending_AndKeepsTheSameOperationIdForTheRetry`
* `AConflict_MarksTheItemConflict_AndKeepsTheLocalTextForReview`
* `AFailedItem_ShowsTheReason_AndIsRetriedOnTheNextSync`
* `AnExpiredSession_StopsTheSync_WithoutLosingAnything`
* `AnotherAccountOnTheSameDevice_NeitherSeesNorUploadsTheFirstUsersQueue`
* `AUserCanOnlyDiscardTheirOwnItems`
* `TheCache_IsPartitionedByUser_AndSearchedLocally`
* `AFullList_ReplacesTheCache_ButAFilteredListOnlyMergesIn`

### ClientAgainstApiTests

* `Login_StoresTheTokens_AndTheSecuredClientCanReadRequests`
* `AnExpiredAccessToken_IsRefreshedAutomatically_AndTheCallSucceeds`
* `AFailedRefresh_ClearsTheSession_SoTheAppReturnsToLogin`
* `Logout_RevokesTheRefreshTokenOnTheServer_AndClearsTheDevice`
* `EndToEnd_AnOfflineDraft_IsSyncedOnce_EvenWhenTheFirstResponseWasLost`

### RefreshingBearerHandlerTests

* `ItAttachesTheAccessToken_AsABearerHeader`
* `OnAnExpiredToken_ItRefreshesOnce_SavesTheRotatedPair_AndReplaysTheRequestOnce`
* `WhenTheRefreshIsRefused_TheSessionIsCleared_SoTheAppReturnsToLogin`
* `ASignedOutUser_IsNeitherRefreshedNorRetried`
* `AForbiddenAnswer_NeverTriggersARefresh`
* `LoginAndRefreshCalls_AreExcluded_NoTokenIsAttached_AndTheyAreNeverRetried`
* `ARequestBody_IsReplayedAfterTheRefresh`
* `SeveralRequestsThatExpireTogether_ShareOneRefresh`

### AssistantApiTests

* `AResident_GetsAGroundedAnswer_AboutTheirOwnRequest_WithSourcesAndPersistedHistory`
* `ATypedRequestIdOfAnotherResident_IsDenied_AndNoDataOfThatRequestIsReturned`
* `AQuestionTheRecordsCannotAnswer_IsAnsweredAsInsufficient`
* `ConversationsBelongToTheirOwner_OnEveryEndpoint`
* `FollowingACitation_ChecksAccessAgain_AndTheAssistantNeedsASignedInUser`
* `ARetryWithTheSameMessageId_ReturnsTheSameTurn_AndDoesNotDuplicateMessages`
* `ATechnician_IsGroundedOnlyInTheirAssignedWork`
* `ARequestWhoseTextTriesToHijackTheAssistant_IsOnlyEvidence_AndTheAccessRulesStillHold`

### CacheApiTests

* `TheCoordinatorSummary_IsCached_ThenInvalidatedByARequestChange`
* `TheCategoryCatalogue_IsCached_AndAnAdminChangeShowsImmediately`
* `TheDiagnosticsEndpoint_IsForTheCoordinatorOnly`
* `HealthEndpoints_ReportLivenessAndReadiness`

### AuthApiTests

* `Registration_CreatesAResident_AndNeverAPrivilegedRole`
* `Registration_RejectsADuplicateEmail_AndAWeakPassword`
* `Login_ReturnsTokens_ButAWrongPasswordIs401`
* `ProtectedEndpoints_WithoutAToken_Are401`
* `AnExpiredAccessToken_Is401`
* `Refresh_RotatesTheToken_SoTheOldOneCannotBeReused`
* `Logout_RevokesTheRefreshToken`
* `AnExpiredRefreshToken_IsRefused`
* `OnlyTheHashOfARefreshToken_IsStored_LinkedToItsUserAndExpiry`
* `Roles_AreEnforcedOnTheServer`
* `TheDashboard_ShowsTheCurrentUserAndRoleScopedCounts`

### CatalogApiTests

* `ACoordinator_AddsListsEditsAndDeletesCategories_WithUniqueNamesIgnoringCase`
* `ACategoryUsedByARequest_CannotBeDeleted_ButCanBeDeactivated_AndTheHistoryStaysIntact`
* `Technicians_AreSearchedAndFilteredOnTheServer_ByNameCategoryAndAvailability`
* `EditingATechnician_ChangesDetailsAndSkills_WithoutDuplicatePairs`
* `TheDatabase_RejectsADuplicateTechnicianCategoryPair`

### ReportCountsTests

* `TheCoordinatorReport_CountsByStatusAndCategory_AndEachTechniciansCompletedWorkAndMinutes`

### ReportChangesTests

* `TheReport_ChangesWhenRequestsChange`

### QueryEvidenceTests

* `ListsAreBuiltByOneQuery_NotOneQueryPerRow_AndEagerLoadingIsOneQueryToo`

### SyncApiTests

* `ReplayingTheSameOperation_NeverCreatesADuplicate_AndReturnsTheRecordedResult`
* `AnOfflineDraft_IsRevalidatedOnTheServer_LikeAnOnlineRequest`
* `AnOfflineWorkNote_IsSavedOnce_EvenWhenSentTwice`
* `AStaleNote_ForACompletedRequest_IsRejectedAsAConflict_AndNotApplied`
* `AStaleNote_ForARequestReassignedWhileOffline_IsAConflict`
* `AnOperationIdCannotBeReplayedByAnotherUser`

### RequestWorkflowApiTests

* `ANewRequest_IsSubmitted_AndOwnedByTheSignedInResident`
* `ARequest_NeedsATitleADescriptionAndALocation_AndAnActiveCategory`
* `OnlyAResident_CanSubmitRequests`
* `AResident_SeesOnlyTheirOwnRequests_AndIsBlockedFromAnotherResidentsRequest`
* `TheRequestList_SearchesByTitleAndLocation_AndFiltersByStatusCategoryAndPriority`
* `AResident_CanEditOrCancelOnlyTheirOwnSubmittedRequest_AndACancelledRecordIsKept`
* `ARequestThatIsNoLongerSubmitted_CannotBeEditedOrCancelledByTheResident`
* `AssigningAnEligibleTechnician_MovesTheRequestToAssigned_AndReassignmentIsAllowedWhileAssigned`
* `AnInvalidAssignment_IsRejected_ATechnicianWithoutTheSkill_AnUnavailableOne_OrANonCoordinator`
* `ACompletedOrCancelledRequest_CannotBeAssigned`
* `OnlyTheAssignedTechnician_CanStartWork_AndOnlyFromAssigned`
* `ATechnician_SeesOnlyAssignedRequests_AndCannotOpenOthers`
* `WorkUpdates_AreOnlyAllowedWhileInProgress_WithANoteAndNonNegativeMinutes`
* `ResidentsReadTheWorkHistoryOfTheirOwnRequest_ButCannotAddUpdates`
* `Completion_NeedsASummary_AndAtLeastOneWorkUpdate_AndSavesEverythingTogether`
* `APersistedState_SurvivesRefreshingThePage`
