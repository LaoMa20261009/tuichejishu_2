package main

import (
	"archive/zip"
	"bytes"
	_ "embed"
	"fmt"
	"io"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
)

//go:embed runtime.zip
var payload []byte

func unpack(dir string) error {
	archive, err := zip.NewReader(bytes.NewReader(payload), int64(len(payload)))
	if err != nil {
		return err
	}

	for _, entry := range archive.File {
		relative := filepath.FromSlash(entry.Name)
		if !filepath.IsLocal(relative) {
			return fmt.Errorf("invalid package path: %q", entry.Name)
		}
		destination := filepath.Join(dir, relative)
		if err := os.MkdirAll(filepath.Dir(destination), 0700); err != nil {
			return err
		}
		if err := extract(entry, destination); err != nil {
			return err
		}
	}
	return nil
}

func extract(entry *zip.File, destination string) error {
	source, err := entry.Open()
	if err != nil {
		return err
	}
	defer source.Close()
	target, err := os.OpenFile(destination, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
	if err != nil {
		return err
	}
	_, err = io.Copy(target, source)
	closeErr := target.Close()
	if err != nil {
		return err
	}
	return closeErr
}

func run() error {
	dir, err := os.MkdirTemp("", "tuiche-packing-")
	if err != nil {
		return err
	}
	defer os.RemoveAll(dir)
	if err := unpack(dir); err != nil {
		return err
	}
	args := append([]string{"-I", "-B", "desktop.py"}, os.Args[1:]...)
	command := exec.Command(filepath.Join(dir, "python.exe"), args...)
	command.Dir = dir
	command.Stdout, command.Stderr = os.Stdout, os.Stderr
	return command.Run()
}

func main() {
	// The child shares this console and handles Ctrl+C. Keep the parent alive
	// until the child exits so it can remove the extracted runtime.
	interrupt := make(chan os.Signal, 1)
	signal.Notify(interrupt, os.Interrupt)
	defer signal.Stop(interrupt)
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, err)
		if len(os.Args) == 1 {
			fmt.Println("Press Enter to close.")
			fmt.Scanln()
		}
		os.Exit(1)
	}
}
