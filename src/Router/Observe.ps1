# Applied to the pinned source tree by Build.ps1. Capture the chosen action
# while its structured metadata and index still refer to the same match.
Copy-Item -LiteralPath "$PSScriptRoot/rule_kind_windows.go" -Destination route/rule
Copy-Item -LiteralPath "$PSScriptRoot/decision_windows.go" -Destination route
Copy-Item -LiteralPath "$PSScriptRoot/decision_windows_test.go" -Destination route

Replace-RouterSource 'route/router.go' 'type Router struct {' "type Router struct {`n`thappy *decisionSink"
$create = 'router := route.NewRouter(ctx, logFactory, routeOptions, dnsOptions)'
Replace-RouterSource 'box.go' $create "$create`n`trouter.ObserveHappy(logFactory, routeOptions.FindProcess, options.Inbounds)"

$path = 'route/route.go'
$prepare = 'fatalErr = r.prepareMatchMetadata(ctx, metadata)'
Replace-RouterSource $path $prepare "tick := r.happy.start(metadata)`n`t$prepare"
$terminal = 'actionType == C.RuleActionTypeHijackDNS {'
Replace-RouterSource $path $terminal "$terminal`n`t`t`tr.happy.record(tick, metadata, currentRule, currentRuleIndex, false)"

# Reject and offloaded actions can finish in the TUN verdict itself. A
# continued verdict emits nothing until the later connection actually routes.
$prepare = 'metadata.PreMatch = true'
Replace-RouterSource $path $prepare "$prepare`n`ttick := r.happy.start(&metadata)"
$reject = 'rejectErr := action.Error(r.ctx)'
Replace-RouterSource $path $reject "r.happy.record(tick, &metadata, currentRule, currentRuleIndex, true)`n`t`t`t$reject"
$route = 'applyRouteOptionsOverride(&metadata, &action.RuleActionRouteOptions)'
$flow = 'r.preMatchFlow(ctx, &metadata, packetDestination, currentRule, action.Outbound)'
Replace-RouterSource $path "$route`n`t`t`treturn $flow" "$route`n`t`t`tresult := $flow`n`t`t`tr.happy.preMatch(tick, &metadata, currentRule, currentRuleIndex, result)`n`t`t`treturn result"
