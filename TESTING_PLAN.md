# QueryCopilot Unit Testing Plan

## Overview
Comprehensive unit testing strategy for all QueryCopilot components, ensuring high coverage, reliability, and maintainability.

## Current Test Coverage
✅ **Tested Components:**
- ChatOrchestrator (5 tests)
- QueryRunner Validation (5 tests)
- ResponseParser (5 tests)
- ResultRedactor (3 tests)
- SchemaService (2 tests)
- **Total: 19 existing tests**

## Gap Analysis & Testing Plan

### Phase 1: Critical Missing Coverage

#### 1. QueryCopilotControl (UI Component) - HIGH PRIORITY
**Status:** ❌ No tests exist
**Why:** Main user interface, complex layout logic, event handling

**Tests Needed:**
- Control initialization and sizing
- SplitContainer configuration with different screen sizes
- Toolbar button creation and properties
- Left pane (chat transcript, prompt input)
- Right pane (tabs: query, results, log)
- Status bar creation
- Event wiring (Load, SizeChanged, etc.)
- Control state management

**Test Cases:**
```
QueryCopilotControlTests.cs
├── InitializationTests
│   ├── Constructor_CreatesControl_WithCorrectInitialSize
│   ├── Constructor_CreatesAllPanes_AndAddsToControls
│   └── Constructor_WiresAllRequiredEvents
├── SplitContainerLayoutTests
│   ├── ConfigureSplitLayout_SmallScreen_AdaptsProportionally
│   ├── ConfigureSplitLayout_LargeScreen_MaintainsMinimumSizes
│   ├── ConfigureSplitLayout_OnlyConfiguresOnceUntilResize
│   ├── OnSplitSizeChanged_UpdatesLayoutWhenThresholdMet
│   └── SplitterDistance_RespectsPanelMinSizes
├── ToolbarTests
│   ├── Toolbar_ContainsAllExpectedButtons
│   ├── SettingsButton_HasCorrectProperties
│   ├── ReloadMetadataButton_IsInitialized
│   └── NewChatButton_IsInitialized
├── PaneStructureTests
│   ├── LeftPane_ContainsTranscriptAndPrompt
│   ├── RightPane_ContainsTabs
│   ├── QueryTab_HasEditor_AndButtons
│   ├── ResultsTab_HasGrid_AndButtons
│   └── LogTab_HasTextBox
└── StatusBarTests
	├── StatusBar_ShowsConnectionStatus
	├── StatusBar_ShowsModelStatus
	└── StatusBar_ShowsMetadataStatus
```

#### 2. QueryRunner - MEDIUM PRIORITY
**Status:** ⚠️ Partial coverage (validation only)
**Why:** Query execution logic, paging, data handling

**Additional Tests Needed:**
- GetEntitySchema() method
- ExecuteAsync() with various result types
- Paging logic
- Error handling and timeouts
- Large result handling

#### 3. Settings & Configuration - MEDIUM PRIORITY
**Status:** ❌ No tests exist
**Why:** AiSettings, SecretProtector critical for security

**Tests Needed:**
- AiSettings serialization/deserialization
- SecretProtector encryption/decryption
- Settings validation
- Settings persistence

#### 4. LLM Providers - MEDIUM PRIORITY
**Status:** ❌ No tests exist
**Why:** Integration with AI services

**Tests Needed:**
- AnthropicProvider request formatting
- OpenAiCompatibleProvider compatibility
- LlmFactory provider selection
- Error handling for API failures

#### 5. UI Event Handling - MEDIUM PRIORITY
**Status:** ❌ No tests exist
**Why:** User interactions, button clicks, chat flow

**Tests Needed:**
- Send button click handler
- Cancel button behavior
- New chat functionality
- Settings button opens dialog
- Metadata reload

#### 6. PromptBuilder - LOW PRIORITY
**Status:** ❌ No tests exist
**Why:** Prompt generation, edge cases

**Tests Needed:**
- System prompt construction
- Entity schema injection
- Conversation history formatting
- Date/time formatting

### Phase 2: Integration Tests
- End-to-end chat flow
- Query generation and execution
- Result display and export
- Settings persistence and loading

### Phase 3: Performance Tests
- Large schema handling
- Large result set processing
- Memory usage monitoring

## Test Organization Structure
```
QueryCopilot.Tests/
├── Unit/
│   ├── UI/
│   │   ├── QueryCopilotControlTests.cs
│   │   └── SettingsDialogTests.cs
│   ├── Services/
│   │   ├── ChatOrchestratorTests.cs (existing)
│   │   ├── QueryRunnerTests.cs (new)
│   │   ├── SchemaServiceTests.cs (existing)
│   │   └── LlmFactoryTests.cs (new)
│   ├── Infrastructure/
│   │   ├── ResponseParserTests.cs (existing)
│   │   ├── ResultRedactorTests.cs (existing)
│   │   ├── PromptBuilderTests.cs (new)
│   │   └── SecretProtectorTests.cs (new)
│   └── Models/
│       └── AiSettingsTests.cs (new)
├── Integration/
│   ├── ChatFlowTests.cs
│   └── QueryExecutionTests.cs
└── Fixtures/
	└── TestFakes.cs (existing)
```

## Test Quality Metrics
- **Target Coverage:** 80%+
- **Code Quality:** No warnings, follows existing patterns
- **Performance:** All tests complete < 5 seconds
- **Reliability:** 100% pass rate consistently

## Implementation Priority
1. ✅ QueryCopilotControl (most critical)
2. ⏳ Settings & Configuration
3. ⏳ QueryRunner (expanded)
4. ⏳ LLM Providers
5. ⏳ Event Handlers
6. ⏳ PromptBuilder
7. ⏳ Integration Tests

## Tools & Frameworks
- **Framework:** MSTest (3.1.1)
- **SDK:** Microsoft.NET.Test.Sdk (17.10.0-preview)
- **Mocking:** Manual fakes (following existing TestFakes.cs pattern)
- **Assertions:** MSTest Assert methods

## Notes
- Follow existing TestFakes.cs pattern for creating test doubles
- Use [TestMethod] attribute for all test methods
- Use [TestInitialize]/[TestCleanup] for setup/teardown
- Maintain existing test naming convention: `MethodName_Scenario_ExpectedOutcome`
- Document complex test scenarios with comments
- Ensure tests are independent and can run in any order
