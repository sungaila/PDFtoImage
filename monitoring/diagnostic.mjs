import { existsSync } from 'node:fs';
import { plan, platform, report, save } from './common.mjs';

// Preserve partial measurement reports written by the test harness.
if (!existsSync('monitoring/obj/' + plan.kind + '/' + platform + '.json')) {
    if (process.env.MONITOR_SDK_OUTCOME === 'failure') report.errors.push('.NET SDK setup failed; see job log.');
    else report.errors.push('The measurement process produced no report; see job log (step: ' +
        process.env.MONITOR_MEASURE_OUTCOME + ').');
    save();
}
