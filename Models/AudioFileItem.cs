using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Wav2MP3.Models
{
    /// <summary>
    /// Represents a WAV file in the conversion queue.
    /// </summary>
    public class AudioFileItem : INotifyPropertyChanged
    {
        private string _fileName = string.Empty;
        private string _filePath = string.Empty;
        private string _fileSize = string.Empty;
        private string _duration = string.Empty;
        private double _progress;
        private ConversionStatus _status = ConversionStatus.Pending;
        private string _statusText = "Pending";

        public string FileName
        {
            get => _fileName;
            set { _fileName = value; OnPropertyChanged(); }
        }

        public string FilePath
        {
            get => _filePath;
            set { _filePath = value; OnPropertyChanged(); }
        }

        public string FileSize
        {
            get => _fileSize;
            set { _fileSize = value; OnPropertyChanged(); }
        }

        public string Duration
        {
            get => _duration;
            set { _duration = value; OnPropertyChanged(); }
        }

        public double Progress
        {
            get => _progress;
            set { _progress = value; OnPropertyChanged(); }
        }

        public ConversionStatus Status
        {
            get => _status;
            set
            {
                _status = value;
                OnPropertyChanged();
                StatusText = value switch
                {
                    ConversionStatus.Pending => "Pending",
                    ConversionStatus.Converting => "Converting...",
                    ConversionStatus.Completed => "Done",
                    ConversionStatus.Failed => "Failed",
                    _ => "Unknown"
                };
            }
        }

        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public enum ConversionStatus
    {
        Pending,
        Converting,
        Completed,
        Failed
    }
}
