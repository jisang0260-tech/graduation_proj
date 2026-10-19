import argparse
import csv
import json
import statistics
import math
from pathlib import Path


def percentile(values, p):
    ordered = sorted(values)
    if not ordered:
        return None
    position = (len(ordered) - 1) * p / 100
    lower = int(position)
    upper = min(lower + 1, len(ordered) - 1)
    return ordered[lower] + (ordered[upper] - ordered[lower]) * (position - lower)


def analyze(source, output_dir):
    output_dir.mkdir(parents=True, exist_ok=True)
    groups = {}
    invalid = []
    with source.open(encoding='utf-8-sig', newline='') as f:
        reader = csv.DictReader(f)
        expected = reader.fieldnames
        base_fields = ['run', 'pc_rx_us', 'seq', 'tick', 'device_us', 'acq_us',
                       'missed_ticks', 'short_writes', 'target_hz'] + [
                           f's{s}_{axis}' for s in range(1, 4) for axis in 'xyz']
        if (not expected or expected[:18] != base_fields or len(expected) > 21 or
                expected[18:] != [f's{s}_dft321' for s in range(1, len(expected) - 17)]):
            raise ValueError('Unexpected CSV header: expected 18 base columns and up to 3 sensor DFT321 columns.')
        for line_no, raw in enumerate(reader, 2):
            try:
                if None in raw or any(raw.get(k) is None for k in expected):
                    raise ValueError('column count')
                row = {'run': raw['run']}
                for key in expected[1:18]:
                    row[key] = int(raw[key])
                for key in expected[18:]:
                    row[key] = float(raw[key])
                    if not math.isfinite(row[key]):
                        raise ValueError('non-finite DFT321 value')
                if any(not 0 <= row[f's{s}_{axis}'] <= 4095 for s in range(1, 4) for axis in 'xyz'):
                    raise ValueError('ADC value outside 0..4095')
                row['source_row'] = line_no
                groups.setdefault(row['run'], []).append(row)
            except (ValueError, TypeError) as error:
                invalid.append({'source_row': line_no, 'reason': str(error), 'row': raw})

    summary = []
    details = []
    for name, rows in groups.items():
        intervals = []
        missing_frames = duplicates = nonmonotonic_time = late_intervals = 0
        previous = None
        rates = {row['target_hz'] for row in rows}
        if len(rates) != 1:
            raise ValueError(f'Mixed target rates in {name}')
        target = rates.pop()
        for row in rows:
            diagnostic = dict(row)
            diagnostic.update(dt_us='',instant_hz='',seq_delta='',tick_delta='',missing_frames_before='',flag='')
            if previous is not None:
                ds = row['seq'] - previous['seq']
                dt = row['device_us'] - previous['device_us']
                diagnostic.update(seq_delta=ds,tick_delta=row['tick']-previous['tick'],dt_us=dt,missing_frames_before=max(ds-1,0))
                missing_frames += max(ds-1,0)
                flags = []
                if ds <= 0:
                    duplicates += 1
                    flags.append('sequence_not_increasing')
                elif ds > 1:
                    flags.append('receive_gap')
                if dt <= 0:
                    nonmonotonic_time += 1
                    flags.append('device_time_not_increasing')
                else:
                    intervals.append(dt)
                    diagnostic['instant_hz'] = round(1000000 / dt, 3)
                    if target and dt > 1.5 * (1000000 / target):
                        late_intervals += 1
                        flags.append('interval_over_1.5_target_period')
                diagnostic['flag'] = ';'.join(flags)
            details.append(diagnostic)
            previous = row
        span_us = rows[-1]['device_us'] - rows[0]['device_us']
        received_hz = (len(rows)-1)*1000000/span_us if span_us > 0 else None
        acquisition_hz = (rows[-1]['seq']-rows[0]['seq'])*1000000/span_us if span_us > 0 else None
        entry = {
            'run': name, 'target_hz': target, 'received_rows': len(rows),
            'device_span_s': round(span_us/1000000,6),
            'received_hz': round(received_hz,3) if received_hz is not None else None,
            'acquisition_hz': round(acquisition_hz,3) if acquisition_hz is not None else None,
            'missing_received_frames_between_first_last': missing_frames,
            'first_sequence': rows[0]['seq'],
            'missed_scheduled_ticks': rows[-1]['missed_ticks'],
            'short_writes': rows[-1]['short_writes'],
            'duplicate_or_reversed_sequence': duplicates,
            'nonmonotonic_device_time': nonmonotonic_time,
            'intervals_over_1_5_target_period': late_intervals,
            'dt_min_us': min(intervals) if intervals else None,
            'dt_median_us': statistics.median(intervals) if intervals else None,
            'dt_p95_us': percentile(intervals,95),
            'dt_p99_us': percentile(intervals,99),
            'dt_max_us': max(intervals) if intervals else None,
            'dt_std_us': round(statistics.pstdev(intervals),3) if intervals else None,
            'acq_mean_us': round(statistics.mean(r['acq_us'] for r in rows),3),
            'acq_max_us': max(r['acq_us'] for r in rows),
        }
        summary.append(entry)

    summary_path = output_dir / 'sampling_summary.csv'
    details_path = output_dir / 'sampling_intervals.csv'
    if not summary:
        raise ValueError('No valid data rows.')
    with summary_path.open('w',encoding='utf-8-sig',newline='') as f:
        writer = csv.DictWriter(f,fieldnames=list(summary[0]))
        writer.writeheader()
        writer.writerows(summary)
    with details_path.open('w',encoding='utf-8-sig',newline='') as f:
        writer = csv.DictWriter(f,fieldnames=list(details[0]))
        writer.writeheader()
        writer.writerows(details)
    result = {'source':source.name,'invalid_rows':len(invalid),'runs':summary,
              'limits':'First/last reception edges are excluded from receive-gap totals. Device timestamps describe sequential 9-channel frame starts. Raw ADC values are not calibrated acceleration.'}
    (output_dir/'sampling_results.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
    if invalid:
        (output_dir/'invalid_rows.json').write_text(json.dumps(invalid,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps(result,ensure_ascii=False,indent=2))
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('source',type=Path)
    parser.add_argument('--output-dir',type=Path,default=Path(__file__).resolve().parent)
    args = parser.parse_args()
    analyze(args.source,args.output_dir)
