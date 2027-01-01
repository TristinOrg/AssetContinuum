"""Use the same commands and exit codes as the original entry point."""
if __package__:
    from .scenereplay import main
else:
    from scenereplay import main

if __name__ == "__main__":
    main()
