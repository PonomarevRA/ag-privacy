// Command modelbench replays the common synthetic fixture using the Go adapter.
package main

import (
	"bufio"
	"fmt"
	"os"
	"strconv"
	"strings"
	"time"

	models "github.com/PonomarevRA/ag-privacy/adapters/go"
)

func main() {
	args := os.Args[1:]
	engine, err := models.Load(args[0])
	check(err)
	detector, err := engine.OpenFiles(weight(args[1]), weight(args[2]))
	check(err)
	defer detector.Close()
	payload, err := os.ReadFile(args[3])
	check(err)
	rows := strings.Split(strings.TrimSuffix(string(payload), "\n"), "\n")
	records, err := strconv.Atoi(args[4])
	check(err)
	rate, err := strconv.Atoi(args[5])
	check(err)
	out := bufio.NewWriter(os.Stdout)
	defer out.Flush()

	if records == 0 {
		for _, row := range rows {
			spans, err := detector.Detect(row)
			check(err)
			for i, span := range spans {
				if i != 0 {
					fmt.Fprint(out, ",")
				}
				fmt.Fprintf(out, "%d:%d:%d", span.Kind, span.Start, span.End)
			}
			fmt.Fprintln(out)
		}
		return
	}
	for i := 0; i < 1024; i++ {
		_, err := detector.Detect(rows[i%len(rows)])
		check(err)
	}

	samples := make([]sample, records)
	found := 0
	started := time.Now()
	for i := 0; i < records; i++ {
		due := started
		if rate > 0 {
			due = started.Add(time.Second * time.Duration(i+1) / time.Duration(rate))
			time.Sleep(time.Until(due))
		}
		begin := time.Now()
		spans, err := detector.Detect(rows[i%len(rows)])
		end := time.Now()
		check(err)
		found += len(spans)
		samples[i] = sample{end.Sub(begin), end.Sub(due)}
	}
	elapsed := time.Since(started)
	fmt.Fprintf(out, "%d\t%d\n", elapsed.Nanoseconds(), found)
	for _, elapsed := range samples {
		fmt.Fprintf(out, "%d\t%d\n", elapsed.service.Nanoseconds(), elapsed.arrival.Nanoseconds())
	}
}

type sample struct {
	service, arrival time.Duration
}

// weight converts the common omitted-file marker to the Go API's empty path.
func weight(path string) string {
	if path == "-" {
		return ""
	}
	return path
}

// check fails a benchmark without printing any records or model output.
func check(err error) {
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}
